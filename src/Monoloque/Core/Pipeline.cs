using Monoloque.Windows;

namespace Monoloque.Core;

internal sealed class Pipeline(LocalAi local, DraftStore store)
{
    public async Task<Dictation> RunAsync(
        Draft draft, Preferences prefs, Action<string> progress, CancellationToken token, SpeechPart? recognized = null)
    {
        var work = store.WorkPath(draft);
        try
        {
            if (draft.ImportedFile is { } importedPath && !MediaImport.Accepts(importedPath))
                throw new InvalidDataException(T.Get("LocalMediaOnly"));

            if (recognized is null)
            {
                progress(T.Get("ProgressAudio"));
                var files = AudioFiles.Segment(draft.ImportedFile ?? store.RecordingInput(draft), work, token);
                recognized = await local.TranscribeAsync(files, draft.Language, progress, token,
                    preferAccuracy: draft.Action is not null);
            }
            var spoken = recognized;

            string? notice = null;
            var result = spoken.Text;
            string? textEngine = null;
            var language = draft.Language.Length > 0 ? draft.Language : spoken.Language;
            if (draft.NeedsTranslation && language.Length == 0)
                language = OfflineLanguage.Detect(spoken.Text);
            result = TextProcessing.FormatDictation(result, language, prefs.Polish, prefs.SpokenBreaks);
            if (string.IsNullOrWhiteSpace(result))
                throw new InvalidDataException(T.Get("NoSpeech"));

            if (draft.Action is null && draft.NeedsTranslation && language.Length == 0)
                notice = T.Get("UnknownDictationLanguage");
            else if (draft.Action is not null || draft.NeedsTranslation && !Language.Matches(language, draft.TargetLanguage))
            {
                await local.ReleaseModelsAsync(token);
                try { (result, textEngine) = await local.TransformAsync(result, Language.NameOf(draft.TargetLanguage), progress, token, prefs.AllowCpuTranslation, draft.Action, draft.PersonalStyle); }
                catch (Exception error) when (!token.IsCancellationRequested)
                {
                    notice = error.Message == T.Get("TranslationHardware") ? error.Message : T.Get(draft.Action is null ? "TranslationFailed" : "WritingFailed");
                }
            }

            token.ThrowIfCancellationRequested();
            return new(result, draft.IncludeContext ? prefs.Context : "",
                draft.IncludeClipboard ? draft.CopiedItems.ToArray() : [],
                draft.Screenshots.Where(LocalPath.IsLocal).Where(File.Exists).ToArray(), prefs.ScreenshotNote,
                textEngine is null ? spoken.Engine : spoken.Engine + " · " + textEngine, notice)
            { Original = draft.Action is not null || textEngine is not null ? spoken.Text : null };
        }
        finally
        {
            DraftStore.TryDeleteWork(work);
            await local.ReleaseModelsAsync(CancellationToken.None);
        }
    }
}
