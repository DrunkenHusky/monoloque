using Monoloque.Windows;

namespace Monoloque.Core;

internal sealed class Pipeline(LocalAi local, DraftStore store)
{
    public async Task<Dictation> RunAsync(
        Draft draft, Preferences prefs, Action<string> progress, CancellationToken token)
    {
        var work = store.WorkPath(draft);
        try
        {
            if (draft.ImportedFile is { } importedPath && !MediaImport.Accepts(importedPath))
                throw new InvalidDataException(T.Get("LocalMediaOnly"));

            progress(T.Get("ProgressAudio"));
            var files = AudioFiles.Segment(draft.ImportedFile ?? store.RecordingInput(draft), work, token);
            var spoken = await local.TranscribeAsync(files, draft.Language, progress, token);

            string? notice = null;
            var result = spoken.Text;
            string? textEngine = null;
            if (prefs.Polish)
            {
                result = TextProcessing.RemoveHesitations(result, draft.Language);
                try { (result, textEngine) = await local.TransformAsync(result, null, progress, token); }
                catch (Exception) when (!token.IsCancellationRequested) { notice = T.Get("PolishFailed"); }
            }

            if (draft.TargetLanguage.Length > 0)
            {
                try { (result, textEngine) = await local.TransformAsync(result, Language.NameOf(draft.TargetLanguage), progress, token); }
                catch (Exception) when (!token.IsCancellationRequested)
                {
                    notice = string.Join(" ", new[] { notice, T.Get("TranslationFailed") }.OfType<string>());
                }
            }

            token.ThrowIfCancellationRequested();
            return new(result, draft.IncludeContext ? prefs.Context : "",
                draft.IncludeClipboard ? draft.CopiedItems.ToArray() : [],
                draft.Screenshots.Where(LocalPath.IsLocal).Where(File.Exists).ToArray(), prefs.ScreenshotNote,
                textEngine is null ? spoken.Engine : spoken.Engine + " · " + textEngine, notice);
        }
        finally { DraftStore.TryDeleteWork(work); }
    }
}
