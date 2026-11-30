using System.ComponentModel;
using System.Diagnostics;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using Monoloque.Core;
using static Monoloque.Windows.ReleaseUpdate;

namespace Monoloque.Windows;

internal static class UpdateHost
{
    private const int MaxReplyLength = 4096;

    internal static async Task<int> RunAsync(string[] args)
    {
        if (!IsHelperProcess || args is not ["--check"] and not ["--download", _])
            return 2;

        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            using var deadline = new CancellationTokenSource(
                args.Length == 1 ? TimeSpan.FromSeconds(30) : TimeSpan.FromMinutes(20));
            string reply = args.Length == 1
                ? JsonSerializer.Serialize(await ReleaseUpdate.CheckAsync(deadline.Token))
                : JsonSerializer.Serialize(await ReleaseUpdate.DownloadAsync(args[1], deadline.Token));
            Console.Write(reply);
            return 0;
        }
        catch (Exception error) when (error is IOException or InvalidDataException or HttpRequestException or
            OperationCanceledException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or
            JsonException or KeyNotFoundException or FormatException)
        {
            return 1;
        }
    }

    internal static Task<UpdateRelease?> CheckAsync(CancellationToken token) => RequestAsync<UpdateRelease>(["--check"], token);

    internal static async Task<StagedUpdate> StageAsync(string version, CancellationToken token) =>
        await RequestAsync<StagedUpdate>(["--download", version], token) ??
        throw new InvalidDataException(T.Get("UpdateFailed"));

    private static async Task<TReply?> RequestAsync<TReply>(string[] arguments, CancellationToken token)
        where TReply : class
    {
        token.ThrowIfCancellationRequested();
        var helper = Path.Combine(AppContext.BaseDirectory, HelperName);
        if (!LocalPath.IsLocal(helper) || !File.Exists(helper))
            throw new FileNotFoundException(T.Get("UpdateFailed"));

        var info = new ProcessStartInfo(helper)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
            info.ArgumentList.Add(argument);

        using var child = Process.Start(info) ?? throw new InvalidOperationException(T.Get("UpdateFailed"));
        using var cancellation = token.Register(() => Stop(child));
        try
        {
            var buffer = new char[MaxReplyLength + 1];
            int length = await child.StandardOutput.ReadBlockAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (length > MaxReplyLength)
                throw new InvalidDataException(T.Get("UpdateFailed"));
            await child.WaitForExitAsync(token).ConfigureAwait(false);
            if (child.ExitCode != 0 || length == 0)
                throw new InvalidDataException(T.Get("UpdateFailed"));
            return JsonSerializer.Deserialize<TReply>(buffer.AsSpan(0, length));
        }
        finally
        {
            Stop(child);
            await child.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    internal static void StartInstaller(StagedUpdate update)
    {
        var installDirectory = Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory);
        if (!LocalPath.IsLocal(installDirectory))
            throw new IOException(T.Get("LocalDataRequired"));

        var info = new ProcessStartInfo(update.Path)
        {
            UseShellExecute = true,
            WorkingDirectory = installDirectory
        };
        info.ArgumentList.Add("/SILENT");
        info.ArgumentList.Add("/NORESTART");
        info.ArgumentList.Add($"/DIR={installDirectory}");
        info.ArgumentList.Add("/MONOLOQUEUPDATE=1");
        info.ArgumentList.Add($"/MONOLOQUEPID={Environment.ProcessId}");
        using var installer = Process.Start(info) ?? throw new InvalidOperationException(T.Get("UpdateFailed"));
    }

    private static void Stop(Process process)
    {
        try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (process.HasExited) { }
        catch (Win32Exception) when (process.HasExited) { }
    }
}
