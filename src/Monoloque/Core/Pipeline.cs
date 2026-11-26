using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Monoloque.Windows;

namespace Monoloque.Core;

internal sealed class KeyStore(string root)
{
    private string FileName => Path.Combine(root, "openai-key");

    public string? Load()
    {
        if (!File.Exists(FileName))
            return null;
        var data = File.ReadAllBytes(FileName);
        return Encoding.UTF8.GetString(ProtectedData.Unprotect(data, null, DataProtectionScope.CurrentUser));
    }

    public void Save(string key)
    {
        if (string.IsNullOrWhiteSpace(key))
        {
            File.Delete(FileName);
            return;
        }

        var encrypted = ProtectedData.Protect(Encoding.UTF8.GetBytes(key.Trim()), null, DataProtectionScope.CurrentUser);
        File.WriteAllBytes(FileName + ".tmp", encrypted);
        File.Move(FileName + ".tmp", FileName, overwrite: true);
    }
}

internal sealed class Pipeline(LocalAi local, DraftStore store, KeyStore keys)
{
    private static readonly HttpClient OpenAi = new() { Timeout = TimeSpan.FromSeconds(60) };

    public async Task<Dictation> RunAsync(
        Draft draft, Preferences prefs, Action<string> progress, CancellationToken token)
    {
        var work = store.WorkPath(draft);
        try
        {
            progress(T.Get("ProgressAudio"));
            var files = AudioFiles.Segment(draft.ImportedFile ?? store.AudioPath(draft), work, token);
            if (files.Length == 0)
                throw new InvalidDataException(T.Get("NoSpeech"));

            var key = prefs.UseCloud && prefs.CloudConsent ? keys.Load() : null;
            var spoken = string.IsNullOrWhiteSpace(key)
                ? await local.TranscribeAsync(files, draft.Language, progress, token)
                : await TranscribeWithFallbackAsync(files, draft.Language, key, progress, token);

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
                draft.Screenshots.Where(File.Exists).ToArray(), prefs.ScreenshotNote,
                textEngine is null ? spoken.Engine : spoken.Engine + " · " + textEngine, notice);
        }
        finally { DraftStore.TryDeleteWork(work); }
    }

    private async Task<(string Text, string Engine)> TranscribeWithFallbackAsync(
        string[] files, string language, string key, Action<string> progress, CancellationToken token)
    {
        using var race = CancellationTokenSource.CreateLinkedTokenSource(token);
        var cloud = TranscribeCloudAsync(files, language, key, progress, race.Token);
        var initial = await Task.WhenAny(cloud, Task.Delay(TimeSpan.FromSeconds(6), race.Token));
        if (initial == cloud && cloud.IsCompletedSuccessfully)
            return await cloud;

        var onDevice = local.TranscribeAsync(files, language, progress, race.Token);
        var winner = await Task.WhenAny(cloud, onDevice);
        var other = winner == cloud ? onDevice : cloud;
        try
        {
            try { return await winner; }
            catch (Exception) when (!token.IsCancellationRequested) { return await other; }
        }
        finally
        {
            await race.CancelAsync();
            try { await other; }
            catch (Exception) when (other.IsCompleted) { }
        }
    }

    private static async Task<(string Text, string Engine)> TranscribeCloudAsync(
        string[] files, string language, string key, Action<string> progress, CancellationToken token)
    {
        var parts = new List<string>();
        for (var index = 0; index < files.Length; index++)
        {
            token.ThrowIfCancellationRequested();
            progress(T.Format("ProgressSpeech", "GPT Transcribe", index + 1, files.Length));
            using var request = new HttpRequestMessage(HttpMethod.Post, "https://api.openai.com/v1/audio/transcriptions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            var form = new MultipartFormDataContent();
            request.Content = form;
            form.Add(new StringContent("gpt-4o-transcribe"), "model");
            if (!string.IsNullOrEmpty(language))
                form.Add(new StringContent(Language.SpeechCode(language)), "language");

            var audio = new StreamContent(File.OpenRead(files[index]));
            audio.Headers.ContentType = new MediaTypeHeaderValue("audio/wav");
            form.Add(audio, "file", "audio.wav");
            using var response = await OpenAi.SendAsync(request, token);
            response.EnsureSuccessStatusCode();
            using var json = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(token));
            var text = json.RootElement.GetProperty("text").GetString();
            if (!string.IsNullOrWhiteSpace(text))
                parts.Add(text.Trim());
        }

        return parts.Count == 0 ? throw new InvalidDataException(T.Get("NoSpeech")) :
            (string.Join(" ", parts), "GPT Transcribe");
    }
}
