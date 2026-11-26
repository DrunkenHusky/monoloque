using Betalgo.Ranul.OpenAI.ObjectModels.RequestModels;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;

namespace Monoloque.Core;

internal sealed class LocalAi(string dataFolder) : IDisposable
{
    private const string SpeechModel = "whisper-small";
    private const string TextModel = "qwen2.5-1.5b";
    private readonly Dictionary<string, IModel> loaded = new();
    private readonly HashSet<string> failedVariants = [];
    private readonly SemaphoreSlim modelGate = new(1);
    private string SpeechPrepared => Path.Combine(dataFolder, "whisper-prepared");
    private bool providersPrepared;

    public async Task<string> PrepareAsync(bool includeText, Action<string> progress, CancellationToken token)
    {
        var speech = await GetModelAsync(SpeechModel, progress, token);
        if (!includeText)
            return Label(speech);

        var text = await GetModelAsync(TextModel, progress, token);
        return $"{Label(speech)} · {Label(text)}";
    }

    public async Task WarmSpeechAsync(CancellationToken token)
    {
        if (!File.Exists(SpeechPrepared))
            return;

        try { await GetModelAsync(SpeechModel, _ => { }, token, cachedOnly: true); }
        catch (Exception error) when (error is FoundryLocalException or InvalidOperationException or OperationCanceledException or IOException)
        {
            // The foreground transcription will report errors and can download another variant if needed.
        }
    }

    public Task<(string Text, string Engine)> TranscribeAsync(
        string[] files, string language, Action<string> progress, CancellationToken token) =>
        UseModelAsync(SpeechModel, progress, token, async model =>
        {
            var client = await model.GetAudioClientAsync(token);
            client.Settings.Language = string.IsNullOrEmpty(language) ? null : Language.SpeechCode(language);
            client.Settings.Temperature = 0;
            var parts = new List<string>();
            for (var index = 0; index < files.Length; index++)
            {
                progress(T.Format("ProgressSpeech", Label(model), index + 1, files.Length));
                var text = (await client.TranscribeAudioAsync(files[index], token)).Text;
                if (!string.IsNullOrWhiteSpace(text))
                    parts.Add(text.Trim());
            }

            var transcript = string.Join(" ", parts);
            return string.IsNullOrWhiteSpace(transcript)
                ? throw new InvalidDataException(T.Get("NoSpeech"))
                : (transcript, Label(model));
        });

    public Task<(string Text, string Engine)> TransformAsync(
        string text, string? target, Action<string> progress, CancellationToken token) =>
        UseModelAsync(TextModel, progress, token, async model =>
        {
            progress(T.Format(target is null ? "ProgressPolish" : "ProgressTranslate", Label(model)));
            var client = await model.GetChatClientAsync(token);
            client.Settings.Temperature = 0.15f;
            client.Settings.MaxTokens = 768;
            var transformed = await TextProcessing.TransformAsync(text, target, async (instruction, transcript) =>
            {
                token.ThrowIfCancellationRequested();
                var response = await client.CompleteChatAsync(
                    [new ChatMessage { Role = "system", Content = instruction },
                     new ChatMessage { Role = "user", Content = transcript }], token);
                var choice = response.Choices?.FirstOrDefault();
                if (choice is null || choice.FinishReason is "length" or "content_filter")
                    throw new InvalidDataException(T.Get("ModelOutputError"));
                return choice.Message.Content ?? "";
            });
            return (transformed, Label(model));
        });

    private async Task<TValue> UseModelAsync<TValue>(string alias, Action<string> progress,
        CancellationToken token, Func<IModel, Task<TValue>> run)
    {
        while (true)
        {
            var model = await GetModelAsync(alias, progress, token);
            try { return await run(model); }
            catch (FoundryLocalException) when (!token.IsCancellationRequested && model.Info.Runtime?.DeviceType is DeviceType.NPU or DeviceType.GPU)
            {
                await modelGate.WaitAsync(token);
                try
                {
                    failedVariants.Add(model.Id);
                    loaded.Remove(alias);
                    try { await model.UnloadAsync(token); }
                    catch (FoundryLocalException) { token.ThrowIfCancellationRequested(); }
                }
                finally { modelGate.Release(); }
            }
        }
    }

    private async Task<IModel> GetModelAsync(string alias, Action<string> progress, CancellationToken token,
        bool cachedOnly = false)
    {
        await modelGate.WaitAsync(token);
        try { return await LoadModelAsync(alias, progress, token, cachedOnly); }
        finally { modelGate.Release(); }
    }

    private async Task<IModel> LoadModelAsync(string alias, Action<string> progress, CancellationToken token, bool cachedOnly)
    {
        token.ThrowIfCancellationRequested();
        if (loaded.TryGetValue(alias, out var existing))
            return existing;

        if (!FoundryLocalManager.IsInitialized)
        {
            Environment.SetEnvironmentVariable("ORT_DISABLE_TELEMETRY", "1");
            Environment.SetEnvironmentVariable("ORT_TELEMETRY_DISABLED", "1");
            await FoundryLocalManager.CreateAsync(new Configuration
            {
                AppName = "Monoloque",
                AppDataDir = Path.Combine(dataFolder, "ai"),
                LogLevel = LogLevel.Error,
                AdditionalSettings = new Dictionary<string, string> { ["DisableTelemetry"] = "true" }
            }, NullLogger.Instance, token);
        }

        var manager = FoundryLocalManager.Instance;
        if (!providersPrepared)
        {
            progress(T.Get("ProgressProviders"));
            try
            {
                if (manager.DiscoverEps().Any(ep => !ep.IsRegistered))
                {
                    await manager.DownloadAndRegisterEpsAsync((provider, percent) =>
                        progress(T.Format("ProgressDownload", provider, percent)), token);
                }
            }
            catch (FoundryLocalException)
            {
                token.ThrowIfCancellationRequested();
                // A missing provider must not prevent a cached model from running offline.
            }
            providersPrepared = true;
        }

        var catalog = await manager.GetCatalogAsync(token);
        IModel? entry = null;
        try { entry = await catalog.GetModelAsync(alias, token); }
        catch (FoundryLocalException) { token.ThrowIfCancellationRequested(); }

        IReadOnlyList<IModel> candidates = entry?.Variants.Count > 0
            ? entry.Variants
            : (await catalog.GetCachedModelsAsync(token))
                .Where(model => model.Alias == alias)
                .SelectMany(model => model.Variants.Count > 0 ? model.Variants : [model]).ToArray();
        Exception? failure = null;
        foreach (var model in candidates.Where(model => !failedVariants.Contains(model.Id)).OrderBy(model => model.Info.Runtime?.DeviceType switch
        {
            DeviceType.NPU => 0,
            DeviceType.GPU => 1,
            DeviceType.CPU => 2,
            _ => 3
        }))
        {
            try
            {
                token.ThrowIfCancellationRequested();
                if (!await model.IsCachedAsync(token))
                {
                    if (cachedOnly)
                        throw new InvalidOperationException("The preferred variant is not cached.");
                    await model.DownloadAsync(percent => progress(T.Format("ProgressDownload", Label(model), percent)), token);
                }

                progress(T.Format("ProgressLoad", Label(model)));
                await model.LoadAsync(token);
                loaded[alias] = model;
                if (alias == SpeechModel && !File.Exists(SpeechPrepared))
                {
                    try { File.WriteAllText(SpeechPrepared, model.Id); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                return model;
            }
            catch (FoundryLocalException error)
            {
                token.ThrowIfCancellationRequested();
                failure = error;
            }
        }

        throw new InvalidOperationException(T.Format("LocalModelUnavailable", alias), failure);
    }

    private static string Label(IModel model) =>
        $"{(model.Alias == SpeechModel ? "Whisper" : "Qwen")} / {model.Info.Runtime?.DeviceType}";

    public void Dispose()
    {
        if (FoundryLocalManager.IsInitialized)
            FoundryLocalManager.Instance.Dispose();
        modelGate.Dispose();
    }
}
