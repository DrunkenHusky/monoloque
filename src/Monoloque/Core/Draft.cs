using System.Globalization;
using System.Text.Json;

namespace Monoloque.Core;

internal sealed record Preferences
{
    public string Language { get; set; } = "";
    public string TargetLanguage { get; set; } = "";
    public bool Polish { get; set; }
    public string Microphone { get; set; } = "";
    public int MaxMinutes { get; set; } = 15;
    public bool AlwaysOnTop { get; set; } = true;
    public bool LaunchAtLogin { get; set; }
    public bool Sounds { get; set; }
    public string Theme { get; set; } = "system";
    public string UiLanguage { get; set; } = "system";
    public string RecordShortcut { get; set; } = "Ctrl+Alt+Space";
    public string HistoryShortcut { get; set; } = "Ctrl+Alt+V";
    public bool AllowMicrophone { get; set; }
    public bool AllowScreenshots { get; set; }
    public string AutoCopy { get; set; } = "ask";
    public string ScreenshotShortcut { get; set; } = "Ctrl+Alt+F10";
    public string ScreenshotFolder { get; set; } = "";
    public string SystemScreenshotFolder { get; set; } = "";
    public bool CleanScreenshots { get; set; } = true;
    public bool IncludeSystemScreenshots { get; set; }
    public bool IncludeClipboard { get; set; }
    public string Context { get; set; } = "";
    public string ScreenshotNote { get; set; } = "";
    public bool UseCloud { get; set; }
    public bool CloudConsent { get; set; }
    public bool EnableAutomation { get; set; }
    public string SendTo { get; set; } = "";
    public string AfterCopy { get; set; } = "";
    public double? Left { get; set; }
    public double? Top { get; set; }
}

internal sealed class Draft
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public string? ImportedFile { get; init; }
    public string Language { get; init; } = "";
    public string TargetLanguage { get; set; } = "";
    public bool IncludeContext { get; set; }
    public bool IncludeClipboard { get; set; }
    public List<string> Screenshots { get; init; } = [];

    [System.Text.Json.Serialization.JsonIgnore]
    public List<string> CopiedItems { get; } = [];
}

internal sealed record Dictation(
    string Text, string Context, string[] CopiedItems, string[] Screenshots, string ScreenshotNote,
    string Engine, string? Notice)
{
    public DateTimeOffset CreatedAt { get; } = DateTimeOffset.Now;

    public string ClipboardText
    {
        get
        {
            var sections = new List<string> { Text };
            if (!string.IsNullOrWhiteSpace(Context))
                sections.Add(T.Get("ContextLabel") + "\n" + Context);
            if (CopiedItems.Length > 0)
                sections.Add(T.Get("ClipboardLabel") + "\n" + string.Join("\n", CopiedItems));
            if (Screenshots.Length > 0)
                sections.Add(T.Get("ScreenshotsLabel") + "\n" + string.Join("\n", Screenshots) +
                    (string.IsNullOrWhiteSpace(ScreenshotNote) ? "" : "\n" + ScreenshotNote));
            return string.Join("\n\n", sections);
        }
    }
}

internal sealed class DraftStore(string root)
{
    private string PendingPath => Path.Combine(root, "pending.json");
    public string AudioPath(Draft draft) => Path.Combine(root, $"{draft.Id:N}.wav");
    public string WorkPath(Draft draft) => Path.Combine(root, $"processing-{draft.Id:N}");

    public Preferences LoadPreferences() => Read<Preferences>(Path.Combine(root, "preferences.json")) ?? new();
    public void SavePreferences(Preferences value) => Write(Path.Combine(root, "preferences.json"), value);

    public Draft? LoadDraft()
    {
        var draft = Read<Draft>(PendingPath);
        if (draft is not null && (draft.ImportedFile is not null ||
            File.Exists(AudioPath(draft)) && new FileInfo(AudioPath(draft)).Length > 44))
            return draft;

        if (draft is not null)
            Discard(draft);
        return null;
    }

    public void SaveDraft(Draft draft) => Write(PendingPath, draft);

    public void Complete(Draft draft)
    {
        File.Delete(PendingPath);
        TryDelete(AudioPath(draft));
    }

    public void Discard(Draft draft)
    {
        File.Delete(PendingPath);
        TryDelete(AudioPath(draft));
        foreach (var file in draft.Screenshots.Where(IsMonoloqueScreenshot))
            TryDelete(file);
    }

    public void CleanWorkDirectories()
    {
        foreach (var folder in Directory.EnumerateDirectories(root, "processing-*"))
            TryDeleteWork(folder);
        foreach (var file in Directory.EnumerateFiles(root, "*.wav"))
        {
            if (Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out var id) &&
                Read<Draft>(PendingPath)?.Id != id)
                TryDelete(file);
        }
    }

    public static void TryDeleteWork(string folder)
    {
        try { Directory.Delete(folder, recursive: true); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static void TryDelete(string file)
    {
        try { File.Delete(file); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public static bool IsMonoloqueScreenshot(string file)
    {
        var name = Path.GetFileNameWithoutExtension(file);
        return string.Equals(Path.GetExtension(file), ".png", StringComparison.OrdinalIgnoreCase) &&
            name.StartsWith("Monoloque-", StringComparison.Ordinal) && name.Length > 43 &&
            Guid.TryParseExact(name[^32..], "N", out _);
    }

    private static TData? Read<TData>(string path) where TData : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<TData>(File.ReadAllText(path)) : null; }
        catch (JsonException) { return null; }
        catch (IOException) { return null; }
    }

    private static void Write<TData>(string path, TData value)
    {
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, JsonSerializer.Serialize(value));
        File.Move(temporary, path, overwrite: true);
    }
}

internal sealed record Language(string Id, string Name, string Label)
{
    public static readonly Language[] Entries = Create();

    private static Language[] Create()
    {
        var languages = new (string Code, string ModelName)[]
        {
            ("ar", "Arabic"), ("ca", "Catalan"), ("cs", "Czech"), ("da", "Danish"), ("de", "German"),
            ("el", "Greek"), ("en", "English"), ("es", "Spanish"), ("fi", "Finnish"), ("fr", "French"),
            ("he", "Hebrew"), ("hi", "Hindi"), ("hr", "Croatian"), ("hu", "Hungarian"), ("id", "Indonesian"),
            ("it", "Italian"), ("ja", "Japanese"), ("ko", "Korean"), ("ms", "Malay"), ("nl", "Dutch"),
            ("no", "Norwegian Bokmål"), ("pl", "Polish"), ("pt", "Portuguese"), ("ro", "Romanian"),
            ("ru", "Russian"), ("sk", "Slovak"), ("sl", "Slovenian"), ("sv", "Swedish"), ("th", "Thai"),
            ("tr", "Turkish"), ("uk", "Ukrainian"), ("vi", "Vietnamese"), ("zh-Hans", "Simplified Chinese"),
            ("zh-Hant", "Traditional Chinese")
        };
        return languages.Select(x => new Language(x.Code, x.ModelName,
            CultureInfo.GetCultureInfo(x.Code == "no" ? "nb" : x.Code).NativeName))
            .OrderBy(x => x.Label, StringComparer.CurrentCultureIgnoreCase).ToArray();
    }

    public static string NameOf(string id) => Entries.FirstOrDefault(l => l.Id == id)?.Name ?? id;
    public static string SpeechCode(string id) => id.StartsWith("zh-", StringComparison.Ordinal) ? "zh" : id;
    public static bool IsRightToLeft(string text)
    {
        foreach (var character in text)
        {
            if (!char.IsLetter(character))
                continue;
            return character is >= '\u0590' and <= '\u08FF' or >= '\uFB1D' and <= '\uFEFF';
        }
        return false;
    }
}
