using System.Globalization;
using System.Text.Json;
using System.Security.Cryptography;
using Monoloque.Windows;
using NAudio.Wave;

namespace Monoloque.Core;

internal sealed record WritingAction
{
    internal const string EmailName = "E-Mail";
    internal const string EmailPrompt =
        "Formuliere eine versandfertige E-Mail. Liegt bereits eine ausformulierte Nachricht vor, bewahre ihren Wortlaut, Ton und Aufbau. " +
        "Korrigiere Grammatik und einzelne Hörfehler, wenn das gemeinte Wort aus dem Satz eindeutig hervorgeht. " +
        "Übernimm mehrdeutige Stellen wörtlich. Bewahre Namen, Beträge, Fristen, rechtliche Begriffe, Verneinungen, Zusagen und Unterschrift. " +
        "Behandle einleitende Arbeitsanweisungen und Hintergrundinformationen als Kontext für die eigentliche Nachricht. " +
        "Gib die E-Mail als Klartext mit echten Absatzumbrüchen aus.";
    internal const string PreviousEmailPrompt =
        "Formuliere eine kurze, versandfertige E-Mail. Falls die Notizen bereits eine Anrede und den Wortlaut enthalten, übernimm diese Nachricht und korrigiere nur Grammatik und erkennbare Versprecher. Vorangehende Anweisungen und Hintergrund gehören nicht in die E-Mail. Behalte Sprecher, Empfänger, Namen, Fristen und Unterschrift bei. Erfinde keine Details.";

    public string Name { get; set; } = "";
    public string Prompt { get; set; } = "";

    internal void UpgradeBuiltInPrompt()
    {
        if (Name == EmailName && Prompt == PreviousEmailPrompt)
            Prompt = EmailPrompt;
    }
}

internal sealed record Preferences
{
    public string Language { get; set; } = "";
    public string TargetLanguage { get; set; } = "";
    public bool MediumSpeech { get; set; }
    public bool AllowCpuTranslation { get; set; } = true;
    public bool SpokenBreaks { get; set; } = true;
    public string PersonalStyle { get; set; } = "";
    public List<WritingAction> WritingActions { get; set; } =
    [
        new() { Name = WritingAction.EmailName, Prompt = WritingAction.EmailPrompt },
        new() { Name = "Text überarbeiten", Prompt = "Polish the dictated text. Keep its perspective, tone, facts and structure. Correct grammar and punctuation." }
    ];
    public bool Polish { get; set; }
    public string Microphone { get; set; } = "";
    public int MaxMinutes { get; set; } = 15;
    public bool AlwaysOnTop { get; set; } = true;
    public bool LaunchAtLogin { get; set; }
    public bool AutomaticUpdateChecks { get; set; } = true;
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
    public bool EnableAutomation { get; set; }
    public string LastSeenRelease { get; set; } = "";
    public double? Left { get; set; }
    public double? Top { get; set; }
}

internal sealed class Draft
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public WritingAction? Action { get; init; }
    public string PersonalStyle { get; init; } = "";
    public bool MediumSpeech { get; init; }
    // Older recordings did not store their mode. Treat that case as unknown on recovery.
    public bool? IsInstant { get; init; }
    public string? ImportedFile { get; init; }
    public string Language { get; init; } = "";
    public string TargetLanguage { get; set; } = "";
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsTranslation => TargetLanguage.Length > 0 && !Core.Language.Matches(Language, TargetLanguage);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool NeedsTextModel => Action is not null || NeedsTranslation;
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
    [System.Text.Json.Serialization.JsonIgnore]
    public string? Original { get; init; }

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
    private static readonly JsonSerializerOptions JsonOptions = new() { RespectNullableAnnotations = true };
    private string PendingPath => CheckedPath("pending.json");
    public string AudioPath(Draft draft) => CheckedPath($"{draft.Id:N}.mqa");
    public string RecordingInput(Draft draft)
    {
        string path = AudioPath(draft);
        string legacy = CheckedPath($"{draft.Id:N}.wav");
        if (File.Exists(legacy))
            UpgradeRecording(legacy, path);
        return path;
    }

    public string WorkPath(Draft draft) => CheckedPath($"processing-{draft.Id:N}");

    private string CheckedPath(string name)
    {
        var path = Path.Combine(root, name);
        if (!LocalPath.IsLocal(path))
            throw new IOException(T.Get("LocalFolderRequired"));
        return path;
    }

    public Preferences LoadPreferences()
    {
        // Versions through 0.1.0 could retain an encrypted transcription-service key.
        TryDelete(Path.Combine(root, "openai-key"));
        TryDelete(Path.Combine(root, "openai-key.tmp"));
        TryDelete(Path.Combine(root, "preferences.json.tmp"));
        var preferences = Read<Preferences>(CheckedPath("preferences.json")) ?? new();
        foreach (var action in preferences.WritingActions)
            action.UpgradeBuiltInPrompt();
        return preferences;
    }

    public bool HasSavedPreferences => File.Exists(CheckedPath("preferences.json"));

    public void SavePreferences(Preferences value) => Write(CheckedPath("preferences.json"), value);

    public Draft? LoadDraft()
    {
        var draft = Read<Draft>(PendingPath);
        if (draft is null)
            return null;
        draft.Action?.UpgradeBuiltInPrompt();
        draft.Screenshots.RemoveAll(file => !LocalPath.IsLocal(file));
        // An imported file may be temporarily unavailable. The pipeline checks
        // its path again before reading any audio on retry.
        if (draft.ImportedFile is not null)
            return draft;

        try
        {
            var path = RecordingInput(draft);
            if (File.Exists(path))
            {
                using var recording = PrivateRecording.Open(path);
                if (recording.Length > 0)
                    return draft;
            }
        }
        // A locked or damaged file leaves the UI available for retry and explicit discard.
        catch (Exception e) when (e is IOException or CryptographicException or InvalidDataException or
            UnauthorizedAccessException or FormatException)
        { return draft; }
        Discard(draft);
        return null;
    }

    private static void UpgradeRecording(string legacy, string path)
    {
        // Publish the protected journal atomically before removing the old recording.
        if (!File.Exists(path))
        {
            string staging = path + ".tmp";
            if (!LocalPath.IsLocal(staging))
                throw new IOException(T.Get("LocalFolderRequired"));
            TryDelete(staging);
            try
            {
                using (var input = new WaveFileReader(legacy))
                using (var output = new PrivateRecording(staging, input.WaveFormat))
                {
                    var block = input.WaveFormat.BlockAlign;
                    if (block <= 0)
                        throw new InvalidDataException(T.Get("InvalidMedia"));
                    var buffer = new byte[65536 - 65536 % block];
                    int count;
                    while ((count = input.Read(buffer, 0, buffer.Length)) > 0)
                        output.Write(buffer, 0, count);
                }
                File.Move(staging, path);
            }
            finally { TryDelete(staging); }
        }
        File.Delete(legacy);
    }

    public void SaveDraft(Draft draft) => Write(PendingPath, draft);

    public void Complete(Draft draft)
    {
        File.Delete(PendingPath);
        TryDelete(AudioPath(draft));
        TryDelete(CheckedPath($"{draft.Id:N}.wav"));
    }

    public void Discard(Draft draft)
    {
        Complete(draft);
        foreach (var file in draft.Screenshots.Where(file => IsMonoloqueScreenshot(file) && LocalPath.IsLocal(file)))
            TryDelete(file);
    }

    public void CleanWorkDirectories()
    {
        foreach (var folder in Directory.EnumerateDirectories(root, "processing-*"))
        {
            if (Guid.TryParseExact(Path.GetFileName(folder)["processing-".Length..], "N", out _) &&
                LocalPath.IsLocal(folder))
                TryDeleteWork(folder);
        }
        TryDelete(Path.Combine(root, "pending.json.tmp"));
        var pending = Read<Draft>(PendingPath);
        foreach (var file in Directory.EnumerateFiles(root))
        {
            var name = Path.GetFileName(file);
            if (name.EndsWith(".mqa.tmp", StringComparison.OrdinalIgnoreCase) &&
                Guid.TryParseExact(name[..^8], "N", out _))
                TryDelete(file);
            else if (Path.GetExtension(name) is ".mqa" or ".wav" &&
                Guid.TryParseExact(Path.GetFileNameWithoutExtension(name), "N", out var id) && pending?.Id != id &&
                (pending is not null || !File.Exists(PendingPath)))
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
        if (!File.Exists(path))
            return null;
        var bytes = File.ReadAllBytes(path);
        byte[]? clear = null;
        try
        {
            // Existing JSON is read once and rewritten under the current Windows user's DPAPI key.
            // The DPAPI envelope starts with a binary version field; legacy documents start with '{'.
            var start = 0;
            if (bytes.AsSpan().StartsWith(System.Text.Encoding.UTF8.Preamble))
                start = System.Text.Encoding.UTF8.Preamble.Length;
            while (start < bytes.Length && bytes[start] is 9 or 10 or 13 or 32)
                start++;
            if (start < bytes.Length && bytes[start] == '{')
            {
                var legacy = JsonSerializer.Deserialize<TData>(bytes.AsSpan(start), JsonOptions);
                if (legacy is not null)
                    Write(path, legacy);
                return legacy;
            }
            clear = ProtectedData.Unprotect(bytes, null, DataProtectionScope.CurrentUser);
            return JsonSerializer.Deserialize<TData>(clear, JsonOptions);
        }
        catch (JsonException) { return null; }
        catch (CryptographicException) { return null; }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
            if (clear is not null)
                CryptographicOperations.ZeroMemory(clear);
        }
    }

    private static void Write<TData>(string path, TData value)
    {
        var temporary = path + ".tmp";
        if (!LocalPath.IsLocal(temporary))
            throw new IOException(T.Get("LocalFolderRequired"));
        var clear = JsonSerializer.SerializeToUtf8Bytes(value);
        try
        {
            var encrypted = ProtectedData.Protect(clear, null, DataProtectionScope.CurrentUser);
            // Replace a stale temporary file without writing through an existing link.
            File.Delete(temporary);
            using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(encrypted);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(clear);
            TryDelete(temporary);
        }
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

    internal static string Normalize(string value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var id = Entries.FirstOrDefault(entry => entry.Name.Equals(value, StringComparison.OrdinalIgnoreCase))?.Id ?? value.Trim();
        if (id.StartsWith("zh", StringComparison.OrdinalIgnoreCase))
        {
            if (id.Equals("zh-Hant", StringComparison.OrdinalIgnoreCase) || id is "zh-TW" or "zh-HK") return "zh-Hant";
            if (id.Equals("zh-Hans", StringComparison.OrdinalIgnoreCase) || id is "zh-CN" or "zh-SG") return "zh-Hans";
        }
        return id.Split('-', '_')[0].ToLowerInvariant();
    }

    internal static bool Matches(string source, string target) =>
        target.Length > 0 && Normalize(source) == Normalize(target);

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
