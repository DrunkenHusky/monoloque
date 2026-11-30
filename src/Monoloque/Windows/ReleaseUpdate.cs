using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monoloque.Core;

namespace Monoloque.Windows;

internal static class ReleaseUpdate
{
    private const string Repository = "DrunkenHusky/monoloque";
    private const int MaxReleaseBytes = 512 * 1024;
    private const int MaxChecksumBytes = 1024;
    private const long MaxInstallerBytes = 512L * 1024 * 1024;
    private const string InstallerPrefix = "Monoloque-";
    private static readonly Uri LatestRelease = new($"https://api.github.com/repos/{Repository}/releases/latest");
    private static readonly Version Build = typeof(ReleaseUpdate).Assembly.GetName().Version!;
    private static readonly Version Current = new(Build.Major, Build.Minor, Build.Build);

    internal const string HelperName = "Monoloque.Update.exe";
    internal static string CurrentVersion { get; } = typeof(ReleaseUpdate).Assembly
        .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+', 2)[0] ?? Current.ToString(3);
    internal static bool IsHelperProcess =>
        string.Equals(Path.GetFileName(Environment.ProcessPath), HelperName, StringComparison.OrdinalIgnoreCase);

    internal sealed record UpdateRelease(string Version);
    internal sealed record StagedUpdate(string Version, string Path, string Sha256);
    private sealed record Asset(string Name, long Length, string? Digest);
    private sealed record Release(string Version, Asset Installer, Asset Checksum);

    private static string StagingFolder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Monoloque", "updates");

    internal static async Task<UpdateRelease?> CheckAsync(CancellationToken token)
    {
        using var client = CreateClient();
        var release = await GetLatestAsync(client, token).ConfigureAwait(false);
        return release is null ? null : new UpdateRelease(release.Version);
    }

    internal static async Task<StagedUpdate> DownloadAsync(string version, CancellationToken token)
    {
        using var client = CreateClient();
        var release = await GetLatestAsync(client, token).ConfigureAwait(false);
        if (release is null || release.Version != version)
            throw new InvalidDataException("The selected release is unavailable.");

        string folder = StagingFolder;
        if (!LocalPath.IsLocal(folder))
            throw new IOException("The update directory must be local.");
        Directory.CreateDirectory(folder);
        using var lease = LocalPath.LockFile(Path.Combine(folder, "download.lock"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var downloadToken = timeout.Token;

        byte[] checksum;
        using (var response = await GetAsync(client, AssetUri(release.Version, release.Checksum.Name),
            allowAssetRedirects: true, downloadToken).ConfigureAwait(false))
        {
            EnsureContentLength(response, release.Checksum.Length);
            checksum = await ReadLimitedAsync(response, MaxChecksumBytes, downloadToken).ConfigureAwait(false);
        }
        if (checksum.Length != release.Checksum.Length || release.Checksum.Digest is { } checksumDigest &&
            Convert.ToHexStringLower(SHA256.HashData(checksum)) != checksumDigest)
            throw new InvalidDataException("The release checksum file is invalid.");

        var expected = ParseChecksum(checksum, release.Installer.Name);
        if (release.Installer.Digest is { } installerDigest && installerDigest != expected)
            throw new InvalidDataException("The release provides inconsistent installer checksums.");

        var path = Path.Combine(folder, release.Installer.Name);
        var partial = Path.Combine(folder, $"{Guid.NewGuid():N}.partial");
        if (!LocalPath.IsLocal(path) || !LocalPath.IsLocal(partial))
            throw new IOException("The update directory must be local.");

        try
        {
            using var response = await GetAsync(client, AssetUri(release.Version, release.Installer.Name),
                allowAssetRedirects: true, downloadToken).ConfigureAwait(false);
            EnsureContentLength(response, release.Installer.Length);
            await using var input = await response.Content.ReadAsStreamAsync(downloadToken).ConfigureAwait(false);
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan))
            {
                var header = new byte[2];
                await input.ReadExactlyAsync(header, downloadToken).ConfigureAwait(false);
                if (header[0] != 'M' || header[1] != 'Z')
                    throw new InvalidDataException("The downloaded file is not a Windows installer.");
                hash.AppendData(header);
                await output.WriteAsync(header, downloadToken).ConfigureAwait(false);
                var buffer = new byte[128 * 1024];
                long received = header.Length;
                int count;
                while ((count = await input.ReadAsync(buffer, downloadToken).ConfigureAwait(false)) != 0)
                {
                    received += count;
                    if (received > release.Installer.Length)
                        throw new InvalidDataException("The installer exceeds the declared size.");
                    hash.AppendData(buffer.AsSpan(0, count));
                    await output.WriteAsync(buffer.AsMemory(0, count), downloadToken).ConfigureAwait(false);
                }
                if (received != release.Installer.Length || Convert.ToHexStringLower(hash.GetHashAndReset()) != expected)
                    throw new InvalidDataException("The installer failed its SHA-256 check.");
                await output.FlushAsync(downloadToken).ConfigureAwait(false);
            }
            downloadToken.ThrowIfCancellationRequested();
            if (!LocalPath.IsLocal(path) || !LocalPath.IsLocal(partial))
                throw new IOException("The update directory must be local.");
            File.Move(partial, path, overwrite: true);
            return new StagedUpdate(release.Version, path, expected);
        }
        finally
        {
            if (LocalPath.IsLocal(partial))
                DraftStore.TryDelete(partial);
        }
    }

    internal static async Task<FileStream> OpenVerifiedInstallerAsync(StagedUpdate update, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (!TryStableVersion(update.Version, out var version) || !IsNewer(version) ||
            !MatchesStagingPath(update) || !IsSha256(update.Sha256))
            throw new InvalidDataException("Invalid staged update.");

        var file = new FileStream(update.Path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 4096, FileOptions.Asynchronous | FileOptions.SequentialScan);
        try
        {
            if (file.Length is < 2 or > MaxInstallerBytes || file.ReadByte() != 'M' || file.ReadByte() != 'Z')
                throw new InvalidDataException("The staged file is not a Windows installer.");
            file.Position = 0;
            if (!Convert.ToHexStringLower(await SHA256.HashDataAsync(file, token).ConfigureAwait(false))
                .Equals(update.Sha256, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The staged installer failed its SHA-256 check.");
            file.Position = 0;
            return file;
        }
        catch
        {
            await file.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal static void RemoveStaged(StagedUpdate update)
    {
        if (!TryStableVersion(update.Version, out _) || !MatchesStagingPath(update))
            return;
        try
        {
            using var lease = LocalPath.LockFile(Path.Combine(StagingFolder, "download.lock"));
            DraftStore.TryDelete(update.Path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    internal static void PruneStaged()
    {
        var folder = StagingFolder;
        if (!LocalPath.IsLocal(folder) || !Directory.Exists(folder))
            return;
        try
        {
            using var lease = LocalPath.LockFile(Path.Combine(folder, "download.lock"));
            var suffix = InstallerSuffix();
            foreach (var file in Directory.EnumerateFiles(folder))
            {
                var name = Path.GetFileName(file);
                bool abandonedPartial = name.EndsWith(".partial", StringComparison.OrdinalIgnoreCase) &&
                    Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out _);
                bool installedOrObsolete = name.StartsWith(InstallerPrefix, StringComparison.OrdinalIgnoreCase) &&
                    name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase) && name.Length > InstallerPrefix.Length + suffix.Length &&
                    TryStableVersion(name[InstallerPrefix.Length..^suffix.Length], out var version) && !IsNewer(version);
                if ((abandonedPartial || installedOrObsolete) && LocalPath.IsLocal(file))
                    DraftStore.TryDelete(file);
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
    }

    private static bool MatchesStagingPath(StagedUpdate update) =>
        string.Equals(update.Path, Path.Combine(StagingFolder, InstallerName(update.Version)), StringComparison.OrdinalIgnoreCase) &&
        LocalPath.IsLocal(update.Path);

    private static HttpClient CreateClient()
    {
        if (!IsHelperProcess)
            throw new InvalidOperationException("Release requests require the update helper.");
        var client = new HttpClient(new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            UseCookies = false,
            ConnectTimeout = TimeSpan.FromSeconds(10)
        })
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd($"Monoloque-Update/{CurrentVersion}");
        return client;
    }

    private static async Task<Release?> GetLatestAsync(HttpClient client, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await GetAsync(client, LatestRelease, allowAssetRedirects: false, timeout.Token).ConfigureAwait(false);
        var body = await ReadLimitedAsync(response, MaxReleaseBytes, timeout.Token).ConfigureAwait(false);
        using var json = JsonDocument.Parse(body);
        var root = json.RootElement;
        if (root.GetProperty("draft").GetBoolean() || root.GetProperty("prerelease").GetBoolean())
            return null;
        var tag = root.GetProperty("tag_name").GetString();
        if (tag is null || !tag.StartsWith('v') || !TryStableVersion(tag[1..], out var version))
            return null;
        if (!IsNewer(version))
            return null;

        var installerName = InstallerName(tag[1..]);
        var assets = root.GetProperty("assets");
        return new Release(tag[1..], ReadAsset(assets, installerName, MaxInstallerBytes),
            ReadAsset(assets, installerName + ".sha256", MaxChecksumBytes));
    }

    private static Asset ReadAsset(JsonElement assets, string name, long maxBytes)
    {
        Asset? found = null;
        foreach (var asset in assets.EnumerateArray())
        {
            if (asset.GetProperty("name").GetString() != name)
                continue;
            var size = asset.GetProperty("size").GetInt64();
            if (found is not null || size < 2 || size > maxBytes)
                throw new InvalidDataException("Invalid release asset.");
            var digest = asset.TryGetProperty("digest", out var value) ? value.GetString() : null;
            if (digest is not null && (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase) || !IsSha256(digest[7..])))
                throw new InvalidDataException("Invalid release asset digest.");
            found = new Asset(name, size, digest?[7..].ToLowerInvariant());
        }
        return found ?? throw new InvalidDataException("The release is missing a required installer file.");
    }

    private static async Task<HttpResponseMessage> GetAsync(HttpClient client, Uri address, bool allowAssetRedirects, CancellationToken token)
    {
        for (int redirects = 0; ; redirects++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, address);
            if (!allowAssetRedirects)
                request.Headers.Accept.ParseAdd("application/vnd.github+json");
            var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
                return response;
            using (response)
            {
                if (!allowAssetRedirects || response.StatusCode is not (HttpStatusCode.MovedPermanently or HttpStatusCode.Found or
                    HttpStatusCode.SeeOther or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect))
                    response.EnsureSuccessStatusCode();
                var location = response.Headers.Location;
                if (redirects >= 3 || !IsAssetDelivery(location))
                    throw new InvalidDataException("The update server returned an unexpected redirect.");
                address = location!;
            }
        }
    }

    internal static bool IsAssetDelivery(Uri? uri) => uri is { IsAbsoluteUri: true, IsDefaultPort: true, UserInfo.Length: 0 } &&
        uri.Scheme == Uri.UriSchemeHttps && uri.Host is "release-assets.githubusercontent.com" or "objects.githubusercontent.com";

    private static Uri AssetUri(string version, string file) =>
        new($"https://github.com/{Repository}/releases/download/v{version}/{file}");

    private static string InstallerName(string version) => InstallerPrefix + version + InstallerSuffix();

    private static string InstallerSuffix()
    {
        var architecture = RuntimeInformation.OSArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.Arm64 => "arm64",
            _ => throw new PlatformNotSupportedException("Unsupported Windows architecture.")
        };
        return $"-win-{architecture}-setup.exe";
    }

    private static bool IsNewer(Version version) => IsNewer(version, Current, CurrentVersion.Contains('-'));

    internal static bool IsNewer(Version version, Version installed, bool installedPreview) =>
        version > installed || version == installed && installedPreview;

    internal static bool TryStableVersion(string text, out Version version)
    {
        if (Version.TryParse(text, out var parsed) && parsed.Build is >= 0 and <= ushort.MaxValue &&
            parsed.Major <= ushort.MaxValue && parsed.Minor <= ushort.MaxValue && parsed.Revision == -1 &&
            text == parsed.ToString(3))
        {
            version = parsed;
            return true;
        }
        version = new Version();
        return false;
    }

    private static bool IsSha256(string hash) => hash.Length == 64 && hash.All(char.IsAsciiHexDigit);

    internal static string ParseChecksum(byte[] checksum, string installer)
    {
        var line = Encoding.ASCII.GetString(checksum).TrimEnd('\r', '\n');
        if (line.Length < 66 || line[64..] != $"  {installer}" || !IsSha256(line[..64]))
            throw new InvalidDataException("The checksum does not match the selected installer.");
        return line[..64].ToLowerInvariant();
    }

    private static void EnsureContentLength(HttpResponseMessage response, long expected)
    {
        if (response.Content.Headers.ContentLength is { } length && length != expected)
            throw new InvalidDataException("The downloaded size does not match the release metadata.");
    }

    private static async Task<byte[]> ReadLimitedAsync(HttpResponseMessage response, int limit, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > limit)
            throw new InvalidDataException("The downloaded document is too large.");
        await using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        var buffer = new byte[limit + 1];
        int read = await stream.ReadAtLeastAsync(buffer, buffer.Length, throwOnEndOfStream: false, token).ConfigureAwait(false);
        if (read > limit)
            throw new InvalidDataException("The downloaded document is too large.");
        return buffer.AsSpan(0, read).ToArray();
    }
}
