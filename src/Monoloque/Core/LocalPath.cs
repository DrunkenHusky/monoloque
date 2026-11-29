using Microsoft.Win32;

namespace Monoloque.Core;

internal static class LocalPath
{
    // Inspect ancestors from the drive root inward. Checking the leaf first could already
    // contact a remote server if an intermediate directory is a junction.
    public static bool IsLocal(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) ||
            path[1] != ':' || path[2] is not ('\\' or '/'))
            return false;

        try
        {
            var parts = path[3..].Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Any(InvalidComponent))
                return false;

            var full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
            var root = Path.GetPathRoot(full)!;
            if (new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom))
                return false;
            if (SyncRoots().Any(sync => IsAtOrBelow(full, sync)))
                return false;

            var parent = root;
            foreach (var component in parts.Prepend(""))
            {
                parent = Path.Combine(parent, component);
                try
                {
                    var attributes = File.GetAttributes(parent);
                    if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        return false;
                }
                catch (FileNotFoundException) { break; }
                catch (DirectoryNotFoundException) { break; }
            }
            return true;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            ArgumentException or NotSupportedException or System.Security.SecurityException) { return false; }
    }

    public static FileStream LockFile(string path)
    {
        if (!IsLocal(path))
            throw new IOException(T.Get("LocalDataRequired"));
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
    }

    private static bool InvalidComponent(string name)
    {
        if (name.EndsWith('.') || name.EndsWith(' ') || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            return true;
        var stem = name.Split('.')[0].TrimEnd().ToUpperInvariant();
        return stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$" ||
            stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
            "0123456789¹²³".Contains(stem[3]);
    }

    private static bool IsAtOrBelow(string full, string folder)
    {
        var root = Path.TrimEndingDirectorySeparator(folder);
        return full.Equals(root, StringComparison.OrdinalIgnoreCase) ||
            full.StartsWith(Path.EndsInDirectorySeparator(root) ? root : root + Path.DirectorySeparatorChar,
                StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<string> SyncRoots()
    {
        foreach (var name in new[] { "OneDrive", "OneDriveConsumer", "OneDriveCommercial" })
            if (Environment.GetEnvironmentVariable(name) is { Length: > 0 } folder &&
                NormalizeSyncRoot(folder) is { } root)
                yield return root;

        const string key = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\SyncRootManager";
        using var registry = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
        using var providers = registry.OpenSubKey(key);
        if (providers is null)
            yield break;
        foreach (var provider in providers.GetSubKeyNames())
        {
            using var folders = providers.OpenSubKey(provider + @"\UserSyncRoots");
            if (folders is null)
                continue;
            foreach (var id in folders.GetValueNames())
                if (folders.GetValue(id) is string folder && NormalizeSyncRoot(folder) is { } root)
                    yield return root;
        }
    }

    private static string? NormalizeSyncRoot(string folder)
    {
        try { return Path.IsPathFullyQualified(folder) ? Path.GetFullPath(folder) : null; }
        catch (Exception error) when (error is IOException or ArgumentException or NotSupportedException) { return null; }
    }
}
