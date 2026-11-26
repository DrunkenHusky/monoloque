using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Monoloque.Core;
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
            var panel = new Panel(root, forTests: true);
            var defaults = new Preferences();
            var settings = new SettingsWindow(defaults, false, (_, _) => { });
            panel.Show();
            settings.Show();
            panel.UpdateLayout();
            settings.UpdateLayout();
            Check(((FrameworkElement)panel.Content).ActualWidth >= 400 &&
                ((FrameworkElement)settings.Content).ActualHeight >= 400, "WPF layout on an initialized desktop window");
            settings.Close();
            panel.Hide();
            Check(!defaults.AllowMicrophone && !defaults.AllowScreenshots && !defaults.IncludeClipboard &&
                defaults.AutoCopy == "ask" && !defaults.UseCloud && defaults.AlwaysOnTop, "Initial privacy permissions");

            var secret = new KeyStore(root);
            secret.Save("test-only-key");
            Check(secret.Load() == "test-only-key" &&
                !File.ReadAllText(Path.Combine(root, "openai-key")).Contains("test-only-key"), "DPAPI key storage");
            secret.Save("");
            Check(secret.Load() is null, "Revoking a key");

            var store = new DraftStore(root);
            var draft = new Draft { Language = "de", TargetLanguage = "fr", IncludeClipboard = true };
            draft.CopiedItems.Add("in-memory-only");
            store.SaveDraft(draft);
            using (var writer = new WaveFileWriter(store.AudioPath(draft), new WaveFormat(48000, 16, 2)))
            {
                var audio = new byte[writer.WaveFormat.AverageBytesPerSecond * 31];
                for (var index = 0; index < audio.Length; index += 4)
                    audio[index + 1] = audio[index + 3] = (byte)(index % 96 < 48 ? 7 : 249);
                writer.Write(audio, 0, audio.Length);
            }

            var recovered = store.LoadDraft();
            Check(recovered?.Id == draft.Id && recovered.CopiedItems.Count == 0, "Record recovery and transient clipboard");
            var parts = AudioFiles.Segment(store.AudioPath(draft), store.WorkPath(draft), CancellationToken.None);
            Check(parts.Length == 2, "Long stereo audio is split");
            double seconds = 0;
            foreach (var part in parts)
            {
                using var wav = new WaveFileReader(part);
                Check(wav.WaveFormat is { SampleRate: 16000, Channels: 1 }, "Audio format conversion");
                seconds += wav.TotalTime.TotalSeconds;
            }
            Check(Math.Abs(seconds - 31) < 0.15, "Long audio is not truncated at chunk boundaries");
            store.Complete(draft);
            Check(store.LoadDraft() is null && !File.Exists(store.AudioPath(draft)), "Successful capture cleanup");

            var fluent = TextProcessing.RemoveHesitations("Ähh, wir sehen uns äh morgen, ähm ohne Eile.", "de");
            Check(fluent == "wir sehen uns morgen, ohne Eile.", "German hesitation removal");
            Check(TextProcessing.RemoveHesitations("Schreib „ähh“ um zehn.", "de") == "Schreib „ähh“ um zehn.", "Quoted terms and German prepositions");
            Check(Language.SpeechCode("zh-Hant") == "zh" && Language.IsRightToLeft("هذه جملة"), "Language normalization and RTL");

            VerifyHotkeys();
            Task.Run(VerifyAutomationAsync).GetAwaiter().GetResult();

            var runtime = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "Microsoft.AI.Foundry.Local.Core.dll"));
            NativeLibrary.Free(runtime);
            File.WriteAllText(report, "PASS WPF, audio splitting, retries, DPAPI, filler removal, RTL, global hotkeys, local automation, local AI runtime");
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(report, error.ToString());
            return 1;
        }
        finally { DraftStore.TryDeleteWork(root); }
    }

    internal static int RunModels(string report, string sample)
    {
        var root = Directory.CreateTempSubdirectory("Monoloque-model-test-");
        try
        {
            using var local = new LocalAi(root.FullName);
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
            var result = local.TranscribeAsync([sample], "en", Progress, timeout.Token).GetAwaiter().GetResult();
            Check(result.Text.Contains("country", StringComparison.OrdinalIgnoreCase), "Real audio transcription");
            var translation = local.TransformAsync("Good morning. The meeting starts soon.", "German", Progress, timeout.Token)
                .GetAwaiter().GetResult();
            Check(translation.Text.Contains("Morgen", StringComparison.OrdinalIgnoreCase), "Real translation");
            File.AppendAllLines(report, [$"PASS {result.Engine}, {translation.Engine} in {clock.Elapsed:g} including setup"]);
            return 0;
        }
        catch (Exception error)
        {
            File.AppendAllLines(report, [error.ToString()]);
            return 1;
        }
        finally { DraftStore.TryDeleteWork(root.FullName); }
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
        var server = Automation.ServeAsync(command => Task.FromResult(new AutomationReply(command == "start", command)), stop.Token);
        try
        {
            var reply = await Automation.RequestAsync("start").ConfigureAwait(false);
            Check(reply is { Ok: true, Message: "start" }, "Current-user command pipe");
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
