namespace Monoloque.Core;

internal static class MediaImport
{
    private static readonly string[] Extensions =
        [".wav", ".mp3", ".m4a", ".aac", ".mp4", ".mov", ".wma", ".wmv", ".flac", ".ogg", ".opus", ".webm", ".mkv"];
    public static string DialogFilter => "Audio & Video|" + string.Join(";", Extensions.Select(extension => "*" + extension));

    public static bool Accepts(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)
        && LocalPath.IsLocal(path)
        && File.Exists(path);
}
