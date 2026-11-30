using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Monoloque.Core;
using Microsoft.AI.Foundry.Local;
using Monoloque.Windows;
using NAudio.Wave;

namespace Monoloque;

internal static class SmokeTest
{
    public static int Run(string report)
    {
        var root = Path.Combine(Path.GetTempPath(), $"Monoloque-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            OfflinePolicy.RequireProtection();
            var panel = new Panel(root, forTests: true);
            var defaults = new Preferences();
            var disconnectedMicrophone = Guid.NewGuid().ToString();
            var settings = new SettingsWindow(defaults with { Microphone = disconnectedMicrophone }, _ => { });
            panel.Show();
            settings.Show();
            panel.UpdateLayout();
            settings.UpdateLayout();
            Check(((FrameworkElement)panel.Content).ActualWidth is >= 245 and <= 252 &&
                ((FrameworkElement)panel.Content).ActualHeight <= 100 &&
                ((FrameworkElement)settings.Content).ActualHeight >= 400, "WPF layout on an initialized desktop window");
            Check(panel.MainButton.Width == 32 && panel.MainButton.Content == panel.MainGlyph &&
                System.Windows.Automation.AutomationProperties.GetName(panel.MainButton).Contains(defaults.RecordShortcut),
                "Compact microphone button exposes its shortcut to assistive technology");
            Check(Equals(settings.MicrophoneBox.SelectedValue, disconnectedMicrophone),
                "An unplugged microphone remains selected in settings");
            var preflightFrame = new DispatcherFrame();
            var preflight = panel.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    Check(!await panel.StartRecordingAsync(interactive: false) &&
                        panel.DetailText.Text.Contains(WhisperSpeech.Name, StringComparison.OrdinalIgnoreCase) &&
                        !Directory.EnumerateFiles(root, "*.mqa").Any(), "Missing models block capture before microphone access");
                }
                finally { preflightFrame.Continue = false; }
            }).Task.Unwrap();
            Dispatcher.PushFrame(preflightFrame);
            preflight.GetAwaiter().GetResult();
            VerifyClipboardPrivacy(panel, root);
            VerifyHistorySelection();
            VerifyWhatsNew();
            UpdateVerification.Run();
            settings.Close();
            panel.Hide();
            Check(!defaults.AllowMicrophone && !defaults.AllowScreenshots && !defaults.IncludeClipboard &&
                defaults.AutoCopy == "ask" && defaults.AlwaysOnTop, "Initial privacy permissions");

            var leasePath = Path.Combine(root, "profile.lock");
            using (Core.LocalPath.LockFile(leasePath))
            {
                try
                {
                    using var competing = Core.LocalPath.LockFile(leasePath);
                    throw new InvalidOperationException("Concurrent sessions acquired the same data store");
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
            using (Core.LocalPath.LockFile(leasePath)) { }
            var store = new DraftStore(root);
            var legacyKey = Path.Combine(root, "openai-key");
            File.WriteAllText(legacyKey, "obsolete");
            File.WriteAllText(legacyKey + ".tmp", "obsolete");
            File.WriteAllText(Path.Combine(root, "preferences.json"),
                """{"UseCloud":true,"CloudConsent":true,"Language":"de"}""");
            var migrated = store.LoadPreferences();
            Check(migrated.Language == "de" && !File.Exists(legacyKey) && !File.Exists(legacyKey + ".tmp"),
                "Legacy transcription credentials are purged on upgrade");
            store.SavePreferences(migrated);
            Check(!System.Text.Json.JsonSerializer.Serialize(store.LoadPreferences()).Contains("Cloud", StringComparison.Ordinal),
                "Obsolete remote transcription choices are dropped when saving preferences");

            migrated.Context = "sensitive context";
            migrated.PersonalStyle = "Kurze Sätze";
            migrated.WritingActions = [new() { Name = "Memo", Prompt = "Verfasse eine Notiz" }];
            store.SavePreferences(migrated);
            var saved = store.LoadPreferences();
            Check(saved.PersonalStyle == migrated.PersonalStyle && saved.WritingActions.Single().Prompt == "Verfasse eine Notiz",
                "Personal style and writing prompts survive a restart");
            var oldEmail = new WritingAction { Name = WritingAction.EmailName, Prompt = WritingAction.PreviousEmailPrompt };
            var customEmail = new WritingAction { Name = WritingAction.EmailName, Prompt = "Meine eigene E-Mail-Vorlage" };
            store.SavePreferences(migrated with { WritingActions = [oldEmail, customEmail] });
            var emailActions = store.LoadPreferences().WritingActions;
            Check(emailActions[0].Prompt == WritingAction.EmailPrompt && emailActions[1].Prompt == customEmail.Prompt,
                "Only the earlier built-in email prompt migrates");
            Check(store.LoadPreferences().Context == migrated.Context &&
                !System.Text.Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(root, "preferences.json")))
                    .Contains(migrated.Context), "Protected preferences round trip");

            var draft = new Draft { Language = "de", TargetLanguage = "fr", IncludeClipboard = true, IsInstant = true };
            draft.CopiedItems.Add("in-memory-only");
            store.SaveDraft(draft);
            var format = new WaveFormat(48000, 16, 2);
            byte[] audio = new byte[format.AverageBytesPerSecond * 31];
            for (var index = 0; index < audio.Length; index += 4)
                audio[index + 1] = audio[index + 3] = (byte)(index % 96 < 48 ? 7 : 249);
            // Exercise the upgrade path for a pending WAV from 0.1.0.
            var legacyAudio = Path.Combine(root, $"{draft.Id:N}.wav");
            using (var legacyWriter = new WaveFileWriter(legacyAudio, format))
                legacyWriter.Write(audio, 0, audio.Length);

            var recovered = store.LoadDraft();
            Check(recovered?.Id == draft.Id && recovered.IsInstant == true && recovered.CopiedItems.Count == 0,
                "Recovery preserves the instant mode and excludes transient clipboard items");
            var pendingWriting = new Draft { Action = new() { Name = "Memo", Prompt = "Write a memo" } };
            Check(ModelSetup.NeedsTextModel(new(), pendingWriting) &&
                !ModelSetup.NeedsTextModel(new() { Language = "de", TargetLanguage = "de" }, null),
                "Setup covers the saved draft after a mode change and skips same-language translation");
            VerifyModelFiles(root);
            var privateAudio = store.AudioPath(draft);
            Check(!File.Exists(legacyAudio) && File.ReadAllBytes(privateAudio).AsSpan().IndexOf(audio.AsSpan(0, 128)) < 0,
                "Legacy WAV upgraded to private recording");
            var parts = AudioFiles.Segment(privateAudio, store.WorkPath(draft), CancellationToken.None);
            double seconds = 0;
            int segments = 0;
            foreach (var part in parts)
            {
                using var wav = new WaveFileReader(part);
                Check(wav.WaveFormat is { SampleRate: 16000, Channels: 1 }, "Audio format conversion");
                seconds += wav.TotalTime.TotalSeconds;
                segments++;
            }
            Check(segments == 2 && Math.Abs(seconds - 31) < 0.15, "Long audio is not truncated at chunk boundaries");
            using (var cancellation = new CancellationTokenSource())
            using (var segmentsToCancel = AudioFiles.Segment(privateAudio, store.WorkPath(draft), cancellation.Token).GetEnumerator())
            {
                Check(segmentsToCancel.MoveNext(), "First segment available");
                var scratch = segmentsToCancel.Current;
                cancellation.Cancel();
                try
                {
                    segmentsToCancel.MoveNext();
                    throw new InvalidOperationException("Cancelled segmentation continued");
                }
                catch (OperationCanceledException) { }
                Check(!File.Exists(scratch), "Temporary audio erased on cancellation");
            }
            VerifyPrivateRecording(root, audio, format);
            VerifyLiveWindow(root, audio);
            VerifyCellSwitchAndCorrection();
            VerifyWordAndKeyboard();
            store.Complete(draft);
            Check(store.LoadDraft() is null && !File.Exists(store.AudioPath(draft)), "Successful capture cleanup");
            var sourceFolder = Directory.CreateDirectory(Path.Combine(root, "temporary-source"));
            var sourcePath = Path.Combine(sourceFolder.FullName, "import.wav");
            File.WriteAllBytes(sourcePath, [0]);
            var pendingImport = new Draft { ImportedFile = sourcePath };
            store.SaveDraft(pendingImport);
            var previousSyncRoot = Environment.GetEnvironmentVariable("OneDriveConsumer");
            try
            {
                Environment.SetEnvironmentVariable("OneDriveConsumer", sourceFolder.FullName);
                Check(store.LoadDraft()?.Id == pendingImport.Id && !MediaImport.Accepts(sourcePath),
                    "A now blocked source retains its import draft without opening the file");
            }
            finally { Environment.SetEnvironmentVariable("OneDriveConsumer", previousSyncRoot); }
            store.Discard(pendingImport);

            var fluent = TextProcessing.RemoveHesitations("Ähh, wir sehen uns äh morgen, ähm ohne Eile.", "de");
            Check(fluent == "wir sehen uns morgen, ohne Eile.", "German hesitation removal");
            Check(TextProcessing.RemoveHesitations("Schreib „ähh“ um zehn.", "de") == "Schreib „ähh“ um zehn.", "Quoted terms and German prepositions");
            Check(TextProcessing.RemoveHesitations("Hey, ähh kannst du mir etwas erzählen über dich?", "de")
                == "Hey, kannst du mir etwas erzählen über dich?", "Dictated questions remain questions");
            Check(TextProcessing.RemoveHesitations("Ich, ich finde das sehr, sehr gut.", "de") ==
                "Ich finde das sehr, sehr gut.", "Remove a repeated pronoun and retain intentional emphasis");
            Check(TextProcessing.RemoveHesitations("Äh, ähm!", "de").Length == 0 &&
                TextProcessing.RemoveHesitations("Um, uh.", "en").Length == 0,
                "Discard punctuation left behind by a filler-only transcription");
            Check(TextProcessing.FormatDictation("Hallo neue Zeile Bis morgen neuer Absatz Danke", "de", true, true)
                == "Hallo\r\nBis morgen\r\n\r\nDanke", "Dictated newlines and paragraphs");
            Check(TextProcessing.FormatDictation("Die «neue Zeile» bleibt.", "de", true, true) == "Die «neue Zeile» bleibt.",
                "Quoted line break command stays literal");
            Check(Language.Matches("de-CH", "de") && Language.Matches("German", "de") && !Language.Matches("en", "de") &&
                !new Draft { Language = "de", TargetLanguage = "de" }.NeedsTranslation, "Same-language dictation skips translation");
            Check(VulkanTranslation.FullOffload().IsMatch("offloaded 29/29 layers to GPU") &&
                !VulkanTranslation.FullOffload().IsMatch("offloaded 1/29 layers to GPU"), "Require full GPU layer offload");
            Check(Language.SpeechCode("zh-Hant") == "zh" && Language.IsRightToLeft("هذه جملة"), "Language normalization and RTL");

            var longText = string.Join(" ", Enumerable.Repeat("Das bleibt in einem Absatz.", 35)) +
                "\r\n\r\n" + string.Concat(Enumerable.Repeat("這是一句話。", 120));
            var joined = TextProcessing.TransformAsync(longText, "German", (_, part) => Task.FromResult(part))
                .GetAwaiter().GetResult();
            Check(joined == longText, "Chunk boundaries preserve paragraphs and unspaced writing systems");
            Check(WhisperSpeech.IsActive("npu", "whisper_init_state: Vitis AI encoder model loaded") &&
                WhisperSpeech.IsActive("npu", "whisper_init_state: Vitis AI model loaded") &&
                !WhisperSpeech.IsActive("npu", "whisper_init_state: failed to load Vitis AI model") &&
                WhisperSpeech.IsActive("vulkan", "whisper_backend_init_gpu: using Vulkan0 backend") &&
                !WhisperSpeech.IsActive("vulkan", "whisper_backend_init_gpu: failed to initialize Vulkan0 backend"),
                "Hardware labels require a runtime confirmation");
            VerifyAcceleratorFallback().GetAwaiter().GetResult();
            VerifySetupHost(root);
            VerifyHotkeys();
            Task.Run(VerifyAutomationAsync).GetAwaiter().GetResult();

            var runtime = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "Microsoft.AI.Foundry.Local.Core.dll"));
            NativeLibrary.Free(runtime);
            File.WriteAllText(report, "PASS WPF, live audio windows, recovery setup, model files, filler removal, RTL, global hotkeys, local automation, local AI runtime");
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(report, error.ToString());
            return 1;
        }
        finally { DraftStore.TryDeleteWork(root); }
    }

    internal static int RunModels(string report, string root, string sample, string? question = null)
    {
        try
        {
            using var local = new LocalAi(root);
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(18));
            var clock = Stopwatch.StartNew();
            var previous = "";
            void Progress(string message)
            {
                if (message == previous || (message.StartsWith("Downloading") && !message.EndsWith("0%")))
                    return;
                previous = message;
                File.AppendAllLines(report, [$"{clock.Elapsed:g}  {message}"]);
            }
            T.Apply("en");
            OfflinePolicy.RequireProtection();
            var inventory = local.CheckInstallationAsync(true, true, timeout.Token).GetAwaiter().GetResult();
            Check(inventory.Speech && inventory.Translation && local.LoadedModels == 0, "Offline model preflight does not load weights");
            double duration;
            using (var audio = new WaveFileReader(sample))
                duration = audio.TotalTime.TotalSeconds;
            Check(duration > 0, "Real speech sample duration");
            foreach (var phase in new[] { "cold", "warm" })
            {
                var started = Stopwatch.GetTimestamp();
                var result = local.TranscribeAsync([sample], "en", Progress, timeout.Token).GetAwaiter().GetResult();
                var elapsed = Stopwatch.GetElapsedTime(started).TotalSeconds;
                Check(result.Engine.StartsWith(WhisperSpeech.Name, StringComparison.Ordinal) &&
                    result.Text.Contains("country", StringComparison.OrdinalIgnoreCase), "Real audio transcription uses Whisper Medium");
                File.AppendAllLines(report, [FormattableString.Invariant(
                    $"PASS speech {phase} | {result.Engine} | audio={duration:F2}s elapsed={elapsed:F2}s RTF={elapsed / duration:F3}")]);
            }
            local.ReleaseModelsAsync(timeout.Token).GetAwaiter().GetResult();
            var translateStarted = Stopwatch.GetTimestamp();
            var translation = local.TransformAsync("Good morning. The meeting starts soon.", "German", Progress, timeout.Token)
                .GetAwaiter().GetResult();
            var translationTime = Stopwatch.GetElapsedTime(translateStarted).TotalSeconds;
            Check(translation.Text.Contains("Morgen", StringComparison.OrdinalIgnoreCase), "Real translation");
            File.AppendAllLines(report, [FormattableString.Invariant(
                $"PASS translation cold | {translation.Engine} | elapsed={translationTime:F2}s")]);
            local.ReleaseModelsAsync(timeout.Token).GetAwaiter().GetResult();
            VerifyInstalledImport(local, sample, "en", "country");
            if (question is not null)
            {
                var automatic = local.TranscribeAsync([question], "", Progress, timeout.Token).GetAwaiter().GetResult();
                Check(automatic.Language == "de", "Whisper Medium detects German from the waveform");
                File.AppendAllLines(report, [$"Synthetic question, automatic ASR: {automatic.Language} | {automatic.Text} | Windows language: {OfflineLanguage.Detect(automatic.Text)}"]);
                VerifyInstalledImport(local, question, "", "über dich", "de");
                File.AppendAllLines(report, ["PASS installed panel retained the spoken German question with polishing enabled"]);
                VerifyInstantDictation(local, question, sample, Progress);
                VerifyLivePreview(local, question, Progress);
                File.AppendAllLines(report, ["PASS offline live dictation preserved all three visits when returning to a cell"]);
            }
            var probe = Task.Run(() => local.VerifySpeechAsync(Progress, timeout.Token)).GetAwaiter().GetResult();
            File.AppendAllLines(report, ["PASS offline setup probe | " + probe]);
            Check(local.LoadedModels == 0, "Completed dictation releases its model handles");
            using var process = Process.GetCurrentProcess();
            File.AppendAllLines(report, [$"PASS released models | process working set {process.WorkingSet64 / 1048576} MiB | peak {process.PeakWorkingSet64 / 1048576} MiB"]);
            File.AppendAllLines(report, ["PASS installed panel imported real media, displayed the transcript and cleared its temporary files"]);
            return 0;
        }
        catch (Exception error)
        {
            File.AppendAllLines(report, [error.ToString()]);
            return 1;
        }
    }

    private static void VerifyInstalledImport(LocalAi local, string sample, string language, string expected, string target = "")
    {
        var folder = Directory.CreateTempSubdirectory("Monoloque-import-");
        try
        {
            new DraftStore(folder.FullName).SavePreferences(new Preferences { Polish = true, Language = language, TargetLanguage = target, AutoCopy = "deny" });
            var panel = new Panel(folder.FullName, forTests: true, inference: local);
            var frame = new DispatcherFrame();
            var operation = panel.Dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    panel.Show();
                    await panel.ProcessFileAsync(sample);
                    var preview = (System.Windows.Controls.TextBox)panel.FindName("Preview");
                    Check(preview.IsVisible && preview.Text.Contains(expected, StringComparison.OrdinalIgnoreCase),
                        $"Installed fixture import ({language} → {target}) returned “{preview.Text}” ({panel.DetailText.Text})");
                    if (target.Length > 0)
                        Check(panel.OriginalButton.Visibility == Visibility.Collapsed &&
                            !panel.DetailText.Text.Contains("Qwen", StringComparison.OrdinalIgnoreCase),
                            "Auto-detected German to German does not invoke a text model");
                    Check(!File.Exists(Path.Combine(folder.FullName, "pending.json")) &&
                          !Directory.EnumerateDirectories(folder.FullName, "processing-*").Any(), "Completed import cleanup");
                    panel.Hide();
                }
                finally { frame.Continue = false; }
            }).Task.Unwrap();
            Dispatcher.PushFrame(frame);
            operation.GetAwaiter().GetResult();
        }
        finally { DraftStore.TryDeleteWork(folder.FullName); }
    }

    // Match the Excel automation surface so target switching is tested on runners without Office.
    internal sealed class TestCell(string address)
    {
        public string Address { get; } = address;
        public bool HasFormula { get; set; }
        public bool MergeCells { get; set; }
        public TestSheet Worksheet { get; } = new();
        private object? content;
        public object? Value2
        {
            get => content;
            set => content = value is string s && s.StartsWith((char)39) ? s[1..] : value;
        }
    }

    internal sealed class TestSheet
    {
        public TestBook Parent { get; } = new();
        public string CodeName => "Sheet1";
    }

    internal sealed class TestBook { public string FullName => "Book1"; }

    private static void VerifyCellSwitchAndCorrection()
    {
        var a = new TestCell("A1");
        var b = new TestCell("B1");
        DictationDestination Bind(TestCell cell) => DictationDestination.BindExcelCell((IntPtr)42, cell)!;
        var first = Bind(a);
        var second = Bind(b);
        Check(first.Replace("", "Guten") && second.Replace("", "Freitag"), "First live output in separate cells");
        Check(first.Matches(Bind(a), "Guten") && !first.Matches(Bind(b), "Guten"), "Keep the original cell identity");
        Check(first.Replace("Guten", "Guten\r\nTag") && first.Replace("Guten\r\nTag", "Guten\r\nAbend") &&
            Equals(a.Value2, "Guten\nAbend") && Equals(b.Value2, "Freitag"), "Late multiline correction updates only A1");
        a.Value2 = "Von Hand";
        Check(!first.Replace("Guten\r\nAbend", "Guten Tag") && Equals(a.Value2, "Von Hand"), "Retain manual cell changes");
        b.HasFormula = true;
        Check(!second.Replace("Freitag", "Samstag") && DictationDestination.BindExcelCell((IntPtr)42, b) is null,
            "Preserve formulas created during dictation");
    }

    private static void VerifyWordAndKeyboard()
    {
        var document = new TestWordDocument("Vor Danach\r");
        var view = new TestWordView(new TestWordSelection(document, 4));
        bool focused = true;
        var target = DictationDestination.BindWordCaret((IntPtr)42, view, () => focused);
        Check(target?.Replace("", "Alpha ") == true && document.Text == "Vor Alpha Danach\r",
            "Word inserts at the active caret without replacing neighboring text");
        Check(target!.Replace("Alpha ", "Beta\r\n") && document.Text == "Vor Beta\rDanach\r",
            "Word revises only its own text and preserves a requested paragraph break");
        focused = false;
        Check(!target.Replace("Beta\r\n", "Gamma") && document.Text == "Vor Beta\rDanach\r",
            "Word preserves text when the original pane loses focus");
        view.Selection.End++;
        Check(DictationDestination.BindWordCaret((IntPtr)42, view, () => true) is null,
            "Word never binds a nonempty selection");

        Check(KeyboardDestination.PrintableText("Grüsse\r\n🙂\tText\b") == "Grüsse 🙂 Text",
            "Keyboard fallback emits characters without Enter, Tab or Backspace");
        Check(LiveDictation.ShouldCloseSpan(200, 80, true, 100, keyboard: true) &&
            !LiveDictation.ShouldCloseSpan(200, 80, true, 100, keyboard: false),
            "A short pause finalizes a keyboard section but keeps normal revisions");
    }

    internal sealed class TestWordView(TestWordSelection selection)
    {
        public TestWordSelection Selection { get; } = selection;
    }

    internal sealed class TestWordSelection(TestWordDocument document, int position)
    {
        public int Type => 1;
        public int StoryType => 1;
        public TestWordDocument Document { get; } = document;
        public int Start { get; set; } = position;
        public int End { get; set; } = position;
        public void SetRange(int start, int end) { Start = start; End = end; }
    }

    internal sealed class TestWordDocument(string text)
    {
        public string Text { get; set; } = text;
        public bool ReadOnly => false;
        public int ProtectionType => -1;
        public bool TrackRevisions => false;
        public TestWordRange Content => Range(0, Text.Length);
        public TestWordRange Range(int start, int end) => new(this, start, end);
    }

    internal sealed class TestWordRange(TestWordDocument document, int start, int end)
    {
        public int Start => start;
        public int End => end;
        public string Text
        {
            get => document.Text[Start..End];
            set => document.Text = document.Text[..Start] + value + document.Text[End..];
        }
        public void InsertAfter(string text) => document.Text = document.Text.Insert(End, text);
    }

    private static void VerifyLivePreview(LocalAi local, string voice, Action<string> progress)
    {
        var folder = Directory.CreateTempSubdirectory("Monoloque-preview-test-");
        try
        {
            var store = new DraftStore(folder.FullName);
            var draft = new Draft { IsInstant = false, Language = "de" };
            using var input = new WaveFileReader(voice);
            var bytes = new byte[checked((int)input.Length)];
            input.ReadExactly(bytes);
            var rate = input.WaveFormat.AverageBytesPerSecond;
            var silence = new byte[rate];
            using (var output = new PrivateRecording(store.AudioPath(draft), input.WaveFormat))
            {
                output.Write(bytes, 0, bytes.Length);
                output.Write(silence, 0, silence.Length);
            }

            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
            var frame = new DispatcherFrame();
            var operation = Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var preview = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
                    var live = new LiveDictation(local, store, draft, new Preferences(), rate, _ => { }, timeout.Token,
                        text => preview.TrySetResult(text));
                    var end = bytes.Length + silence.Length;
                    try
                    {
                        live.Tick(0);
                        live.Tick(bytes.Length, level: 0.3f);
                        live.Tick(end);
                        var displayed = await preview.Task.WaitAsync(timeout.Token);
                        Check(displayed.Contains("über dich", StringComparison.OrdinalIgnoreCase),
                            "Live preview receives German text before capture stops");
                    }
                    catch
                    {
                        await live.AbortAsync();
                        throw;
                    }

                    var result = await live.FinishSpeechAsync(end, timeout.Token, progress);
                    Check(result.Engine.StartsWith(WhisperSpeech.Name, StringComparison.Ordinal) &&
                        result.Text.Contains("über dich", StringComparison.OrdinalIgnoreCase),
                        "Final speech reuses the text already recognized during the preview");
                    progress("PASS live transcript updates before stop with Whisper Medium");
                }
                finally { frame.Continue = false; }
            }).Task.Unwrap();
            Dispatcher.PushFrame(frame);
            operation.GetAwaiter().GetResult();
        }
        finally { DraftStore.TryDeleteWork(folder.FullName); }
    }

    private static void VerifyInstantDictation(LocalAi local, string firstAudio, string secondAudio, Action<string> progress)
    {
        var folder = Directory.CreateTempSubdirectory("Monoloque-live-");
        try
        {
            var store = new DraftStore(folder.FullName);
            var draft = new Draft { IsInstant = true };
            progress("Preparing live dictation fixtures");
            var firstInput = ReadSamples(firstAudio);
            var secondInput = ReadSamples(secondAudio);
            Check(firstInput.Format.Equals(secondInput.Format), "Both test recordings use the same format");
            using (var output = new PrivateRecording(store.AudioPath(draft), firstInput.Format))
            {
                output.Write(firstInput.Bytes, 0, firstInput.Bytes.Length);
                output.Write(secondInput.Bytes, 0, secondInput.Bytes.Length);
                output.Write(firstInput.Bytes, 0, firstInput.Bytes.Length);
            }
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
            var a = new TestCell("A1");
            var b = new TestCell("B1");
            DictationDestination Bind(TestCell cell) => DictationDestination.BindExcelCell((IntPtr)42, cell)!;
            var frame = new DispatcherFrame();
            var operation = Dispatcher.CurrentDispatcher.InvokeAsync(async () =>
            {
                try
                {
                    var live = new LiveDictation(local, store, draft, new Preferences(), firstInput.Format.AverageBytesPerSecond,
                        _ => { }, timeout.Token);
                    // Simulate A1, B1, A1 being selected while recognition is still pending.
                    live.ObserveTarget(0, Bind(a));
                    live.ObserveTarget(firstInput.Bytes.Length, Bind(b));
                    live.ObserveTarget(firstInput.Bytes.Length + secondInput.Bytes.Length, Bind(a));
                    progress("Processing three visits in live dictation");
                    var result = await live.FinishAsync(2L * firstInput.Bytes.Length + secondInput.Bytes.Length, timeout.Token, progress);
                    progress("Validating live dictation results");
                    var first = a.Value2 as string ?? "";
                    var second = b.Value2 as string ?? "";
                    var questionCount = System.Text.RegularExpressions.Regex.Matches(first, "über dich", System.Text.RegularExpressions.RegexOptions.IgnoreCase).Count;
                    Check(questionCount == 2 && second.Contains("country", StringComparison.OrdinalIgnoreCase),
                        "Repeated visits to an unchanged cell append all speech");
                    var sentenceEnd = first.IndexOf('?') + 1;
                    Check(sentenceEnd > 0 && result.Text == first[..sentenceEnd] + " " + second + first[sentenceEnd..],
                        "Live history follows spoken order across destinations");

                    var cancelled = new LiveDictation(local, store, draft, new Preferences(), firstInput.Format.AverageBytesPerSecond,
                        _ => { }, timeout.Token);
                    cancelled.ObserveTarget(0, Bind(a));
                    try
                    {
                        using var cancelDuringStop = new CancellationTokenSource();
                        using (cancelled.CancelWith(cancelDuringStop.Token))
                            cancelDuringStop.Cancel();
                        await cancelled.FinishAsync(firstInput.Bytes.Length, CancellationToken.None);
                        throw new InvalidOperationException("Cancelled live finalization returned a transcript");
                    }
                    catch (OperationCanceledException) { }
                    Check(Equals(a.Value2, first) && !Directory.Exists(store.WorkPath(draft)), "Cancelled finalization leaves the destination unchanged");
                }
                finally { frame.Continue = false; }
            }).Task.Unwrap();
            Dispatcher.PushFrame(frame);
            operation.GetAwaiter().GetResult();
        }
        finally { DraftStore.TryDeleteWork(folder.FullName); }

        static (WaveFormat Format, byte[] Bytes) ReadSamples(string path)
        {
            using var wave = new WaveFileReader(path);
            var bytes = new byte[checked((int)wave.Length)];
            wave.ReadExactly(bytes);
            return (wave.WaveFormat, bytes);
        }
    }

    private static void VerifyModelFiles(string root)
    {
        var folder = Path.Combine(root, "model-fixture");
        Directory.CreateDirectory(folder);
        var weights = Path.Combine(folder, "demo.onnx");
        File.WriteAllBytes(weights, []);
        Check(!LocalAi.HasLocalModelFiles(folder, CancellationToken.None), "Empty model weights are not ready");
        File.WriteAllBytes(weights, [1]);
        Check(LocalAi.HasLocalModelFiles(folder, CancellationToken.None), "Model with local weights is ready");
        try { File.CreateSymbolicLink(Path.Combine(folder, "demo.onnx.data"), weights); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return; }
        Check(!LocalAi.HasLocalModelFiles(folder, CancellationToken.None), "Model must not reference a file through a link");
    }

    private static void VerifyLiveWindow(string root, byte[] audio)
    {
        var path = Path.Combine(root, "active.mqa");
        var wave = Path.Combine(root, "window.wav");
        var format = new WaveFormat(16000, 16, 1);
        const int start = 65524, bytesWritten = 150000, completeBytes = 131072;
        long end = bytesWritten;
        using (var writer = new PrivateRecording(path, format))
        {
            writer.Write(audio, 0, bytesWritten);
            writer.Flush();
            Check(AudioFiles.WriteLiveWindow(path, start, ref end, true, wave, CancellationToken.None) is null &&
                !File.Exists(wave), "A closed live section waits for its audio to be available");
            Check(AudioFiles.WriteLiveWindow(path, start, ref end, false, wave, CancellationToken.None) == true &&
                end == completeBytes, "An active live section reads its completed blocks");
            using var reader = new WaveFileReader(wave);
            var excerpt = new byte[checked((int)reader.Length)];
            reader.ReadExactly(excerpt);
            Check(excerpt.AsSpan().SequenceEqual(audio.AsSpan(start, completeBytes - start)), "Live WAV contains only the requested audio window");
        }
        File.Delete(wave);
        File.Delete(path);
    }

    private static void VerifyPrivateRecording(string root, byte[] audio, WaveFormat format)
    {
        string path = Path.Combine(root, "microphone.mqa");
        const int testBytes = 150000;
        using (var output = new PrivateRecording(path, format))
            output.Write(audio, 0, testBytes);
        using (var input = PrivateRecording.Open(path))
        {
            var clear = new byte[testBytes];
            input.ReadExactly(clear);
            Check(input.Length == testBytes && clear.AsSpan().SequenceEqual(audio.AsSpan(0, testBytes)),
                "Authenticated audio round trip");
            input.Position = 65532;
            var acrossBlock = new byte[16];
            input.ReadExactly(acrossBlock);
            Check(acrossBlock.AsSpan().SequenceEqual(audio.AsSpan(65532, 16)), "Live decode seeks across authenticated blocks");
            input.Position = testBytes - 8;
            input.ReadExactly(acrossBlock.AsSpan(0, 8));
            Check(acrossBlock.AsSpan(0, 8).SequenceEqual(audio.AsSpan(testBytes - 8, 8)), "Live decode seeks into the final block");
        }
        // A power loss in the middle of a frame preserves all preceding complete blocks.
        using (var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
            file.SetLength(file.Length - 7);
        using (var input = PrivateRecording.Open(path))
        {
            var clear = new byte[checked((int)input.Length)];
            input.ReadExactly(clear);
            Check(clear.Length == 2 * 65536 && clear.AsSpan().SequenceEqual(audio.AsSpan(0, clear.Length)),
                "Partial capture recovery");
        }
        using (var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
        using (var reader = new BinaryReader(file, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            file.Position = 4;
            int header = reader.ReadInt32();
            long firstPayload = file.Position + header + sizeof(int);
            file.Position = firstPayload;
            int original = file.ReadByte();
            file.Position = firstPayload;
            file.WriteByte((byte)(original ^ 1));
        }
        try
        {
            using var input = PrivateRecording.Open(path);
            input.ReadExactly(new byte[1]);
            throw new InvalidOperationException("Modified encrypted audio accepted");
        }
        catch (System.Security.Cryptography.AuthenticationTagMismatchException) { }
        File.Delete(path);
        using (var writer = new PrivateRecording(path, format))
            writer.Write(new byte[format.AverageBytesPerSecond], 0, format.AverageBytesPerSecond);
        Check(!AudioFiles.Segment(path, Path.Combine(root, "silent-work"), CancellationToken.None).Any(),
            "Silence does not create an inference segment");

        File.Delete(path);
        var pcm24 = new WaveFormat(44100, 24, 2);
        const int alignedBytes = 65538;
        using (var output = new PrivateRecording(path, pcm24))
            output.Write(audio, 0, alignedBytes);
        using (var file = File.Open(path, FileMode.Open, FileAccess.ReadWrite))
            file.SetLength(file.Length - 1);
        using var restored = PrivateRecording.Open(path);
        var restoredAudio = new byte[alignedBytes];
        var read = restored.Read(restoredAudio, 0, restoredAudio.Length);
        Check(read == 65532 && restored.Length == read && restored.Read(restoredAudio, 0, 1) == 0 &&
              restoredAudio.AsSpan(0, read).SequenceEqual(audio.AsSpan(0, read)),
              "Interrupted 24-bit stereo capture returns only complete sample frames");
    }

    private static async Task VerifyAcceleratorFallback()
    {
        var devices = new[] { DeviceType.CPU, DeviceType.NPU, DeviceType.GPU }
            .OrderBy(device => LocalAi.DeviceRank(device)).ToList();
        Check(devices.SequenceEqual([DeviceType.NPU, DeviceType.GPU, DeviceType.CPU]), "Preferred device order");
        var attempts = new List<(int Part, DeviceType Device)>();
        foreach (var part in new[] { 1, 2, 3 })
        {
            var result = await LocalAi.RetryAcceleratorsAsync(
                () => Task.FromResult(devices[0]), device => device, device =>
                {
                    attempts.Add((part, device));
                    if (part == 2 && device != DeviceType.CPU)
                        throw new FoundryLocalException("Simulated accelerator inference failure");
                    return Task.FromResult(part);
                }, device => { devices.Remove(device); return Task.CompletedTask; }, CancellationToken.None);
            Check(result == part, "Retry preserved the active chunk");
        }
        Check(attempts.SequenceEqual([(1, DeviceType.NPU), (2, DeviceType.NPU),
            (2, DeviceType.GPU), (2, DeviceType.CPU), (3, DeviceType.CPU)]),
            "Accelerator fallback retries the failed chunk in order");
    }

    private static void VerifySetupHost(string root)
    {
        var path = Path.Combine(AppContext.BaseDirectory, "Monoloque.ModelSetup.exe");
        var report = Path.Combine(root, "unexpected-report.txt");
        var info = new ProcessStartInfo(path) { UseShellExecute = false, CreateNoWindow = true };
        info.ArgumentList.Add("--smoke-test");
        info.ArgumentList.Add(report);
        using var child = Process.Start(info) ?? throw new InvalidOperationException("Model setup host did not launch.");
        if (!child.WaitForExit(15000))
        {
            child.Kill(entireProcessTree: true);
            throw new InvalidOperationException("Model setup host did not reject an unsupported operation.");
        }
        Check(child.ExitCode == 2 && !File.Exists(report), "Online model setup host rejects dictation app entry points");
    }

    private static void VerifyClipboardPrivacy(Panel panel, string root)
    {
        Check(LocalPath.IsLocal(root) && LocalPath.IsLocal(Path.Combine(root, "new", "capture.png")), "Local destination accepted");
        Check(!LocalPath.IsLocal(@"\\server\share\audio.wav") && !LocalPath.IsLocal(@"C:\data\file:alternate") &&
            !LocalPath.IsLocal(@"\\?\C:\data") && !LocalPath.IsLocal(@"C:\data\CON.png"), "Nonlocal and special paths are refused");
        var oldSync = Environment.GetEnvironmentVariable("OneDriveConsumer");
        try
        {
            Environment.SetEnvironmentVariable("OneDriveConsumer", root.Replace('\\', '/'));
            Check(!LocalPath.IsLocal(Path.Combine(root, "nested", "capture.png")), "Synced folder refused");
        }
        finally { Environment.SetEnvironmentVariable("OneDriveConsumer", oldSync); }

        var privateCopy = Desktop.ClipboardPayload("only here");
        foreach (var format in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            Check(privateCopy.TryGetData<MemoryStream>(format, false, out var flag) && flag.ToArray() is [0, 0, 0, 0],
                "Windows clipboard privacy DWORD: " + format);
        Check(privateCopy.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing", false), "Private clipboard marker");
        Check(Desktop.SupportedImageSize(7680, 4320) && !Desktop.SupportedImageSize(16384, 16384), "Screenshot memory bound");

        panel.ShowPreview("diktat");
        var sequence = Desktop.ClipboardSequence;
        var previous = (System.Windows.Controls.Button)panel.FindName("PreviousButton");
        previous.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
        var preview = (System.Windows.Controls.TextBox)panel.FindName("Preview");
        Check(preview.Text == AppPreviews.Examples[1].Text && Desktop.ClipboardSequence == sequence,
            "History navigation selects an entry without publishing it to the clipboard");
    }

    private static void VerifyHistorySelection()
    {
        var entries = AppPreviews.Examples;
        var window = new HistoryWindow(entries, _ => Task.FromResult(true), () => { });
        try
        {
            window.Entries.SelectedIndex = 1;
            var newest = entries[0] with { Text = "Newly completed dictation" };
            window.SetEntries([newest, .. entries]);
            Check(window.Entries.SelectedIndex == 2, "New dictation preserves the selected history item");
            window.SetEntries([newest, entries[0]]);
            Check(window.Entries.SelectedIndex == -1 && !window.CopyButton.IsEnabled,
                "Removing a selected history item does not select a different transcript for copying");
        }
        finally { window.Close(); }
    }

    private static void VerifyWhatsNew()
    {
        var baseline = new Version(0, 5, 0, 0);
        Check(WhatsNewWindow.IsUnseenVersion(baseline, "") &&
            WhatsNewWindow.IsUnseenVersion(baseline, "0.4.2") &&
            !WhatsNewWindow.IsUnseenVersion(baseline, "0.5.0") &&
            !WhatsNewWindow.IsUnseenVersion(baseline, "0.5.1"),
            "Release notes distinguish first launch, upgrade, repeated launch and downgrade");

        var notes = new WhatsNewWindow("0.5.0");
        try { Check(!string.IsNullOrWhiteSpace(notes.Changes.Text), "Release notes are bundled in the installed assembly"); }
        finally { notes.Close(); }
    }

    private static void VerifyHotkeys()
    {
        var first = new System.Windows.Forms.NativeWindow();
        var second = new System.Windows.Forms.NativeWindow();
        try
        {
            first.CreateHandle(new System.Windows.Forms.CreateParams());
            second.CreateHandle(new System.Windows.Forms.CreateParams());
            using var keys = new Hotkeys(first.Handle);
            using var competing = new Hotkeys(second.Handle);
            keys.Update("Ctrl+Alt+Shift+F21", "Ctrl+Alt+Shift+F22", "Ctrl+Alt+Shift+F23");
            try
            {
                keys.Update("Ctrl+Alt+Shift+F22", "", "Ctrl+Alt+Shift+F22");
                throw new InvalidOperationException("Duplicate hotkey was accepted");
            }
            catch (FormatException) { }
            try
            {
                competing.Update("Ctrl+Alt+Shift+F21", "", "");
                throw new InvalidOperationException("An occupied global hotkey was accepted");
            }
            catch (System.ComponentModel.Win32Exception) { }
            var unavailable = competing.RegisterAvailable("Ctrl+Alt+Shift+F21", "Ctrl+Alt+Shift+F24", "Ctrl+Alt+Shift+F20");
            Check(unavailable.SequenceEqual(["Ctrl+Alt+Shift+F21"]), "One occupied shortcut does not disable the others at launch");
            competing.Update("Ctrl+Alt+Shift+F21", "Ctrl+Alt+Shift+F19", "Ctrl+Alt+Shift+F20",
                ("Ctrl+Alt+Shift+F21", "Ctrl+Alt+Shift+F24", "Ctrl+Alt+Shift+F20"));
            keys.Update("", "", "");
            competing.Update("Ctrl+Alt+Shift+F21", "", "");
        }
        finally
        {
            second.DestroyHandle();
            first.DestroyHandle();
        }
    }

    private static async Task VerifyAutomationAsync()
    {
        using var stop = new CancellationTokenSource();
        var pipeName = $"Monoloque-test-{Guid.NewGuid():N}";
        var calls = 0;
        var server = Automation.ServeAsync(command =>
        {
            Interlocked.Increment(ref calls);
            if (command == "screenshot")
                throw new InvalidOperationException("Simulated capture failure");
            return Task.FromResult(new AutomationReply(command == "start", command));
        }, stop.Token, pipeName);
        try
        {
            var network = new System.Security.Principal.SecurityIdentifier(System.Security.Principal.WellKnownSidType.NetworkSid, null);
            var acl = Automation.CreateSecurity();
            Check(acl.GetAccessRules(true, false, typeof(System.Security.Principal.SecurityIdentifier))
                .OfType<System.IO.Pipes.PipeAccessRule>().Any(rule => rule.IdentityReference.Equals(network) &&
                    rule.AccessControlType == System.Security.AccessControl.AccessControlType.Deny), "Remote pipe access denied");
            try
            {
                await Automation.RequestAsync(new string('x', 300), pipeName).ConfigureAwait(false);
                throw new InvalidOperationException("Oversize command accepted");
            }
            catch (IOException) { }
            var reply = await Automation.RequestAsync("start", pipeName).ConfigureAwait(false);
            Check(calls == 1 && reply is { Ok: true, Message: "start" }, "Local pipe recovers from invalid framing");
            var failedAction = await Automation.RequestAsync("screenshot", pipeName).ConfigureAwait(false);
            Check(failedAction is { Ok: false, Json: null }, "A failed action returns a failure reply");
            reply = await Automation.RequestAsync("start", pipeName).ConfigureAwait(false);
            Check(calls == 3 && reply.Ok, "A failed action leaves the local automation service available");
        }
        finally
        {
            await stop.CancelAsync();
            try { await server.ConfigureAwait(false); }
            catch (OperationCanceledException) { }
        }
    }

    private static void Check(bool passed, string test)
    {
        if (!passed)
            throw new InvalidOperationException(test);
    }
}
