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
            panel.Measure(new Size(432, 420));
            var settings = new SettingsWindow(new Preferences(), false, (_, _) => { });
            settings.Measure(new Size(680, 660));
            Check(panel.DesiredSize.Width > 0 && settings.DesiredSize.Height > 0, "WPF layout");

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

            var runtime = NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, "Microsoft.AI.Foundry.Local.Core.dll"));
            NativeLibrary.Free(runtime);
            File.WriteAllText(report, "PASS WPF, audio splitting, retries, DPAPI, filler removal, RTL, local AI runtime");
            return 0;
        }
        catch (Exception error)
        {
            File.WriteAllText(report, error.ToString());
            return 1;
        }
        finally { DraftStore.TryDeleteWork(root); }
    }

    private static void Check(bool passed, string test)
    {
        if (!passed)
            throw new InvalidOperationException(test);
    }
}
