using Betalgo.Ranul.OpenAI.ObjectModels.RequestModels;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;
using Monoloque.Windows;

namespace Monoloque.Core;

internal sealed class LocalAi(string dataFolder) : IDisposable
{
    private const string SpeechModel = "whisper-small";
    private const string TextModel = "qwen2.5-1.5b";
    private readonly Dictionary<string, IModel> loaded = new();
    private readonly HashSet<string> failedVariants = [];
    private readonly SemaphoreSlim modelGate = new(1);
    internal int LoadedModels => loaded.Count;
    private string SpeechPrepared => Path.Combine(dataFolder, "whisper-prepared");

    public async Task<string> PrepareAsync(bool includeText, Action<string> progress, CancellationToken token)
    {
        if (!ModelSetup.IsHelperProcess)
            throw new InvalidOperationException(T.Format("LocalModelUnavailable", SpeechModel));

        var manager = await InitializeAsync(provisioning: true, token);
        progress(T.Get("ProgressProviders"));
        try
        {
            if (manager.DiscoverEps().Any(ep => !ep.IsRegistered))
                await manager.DownloadAndRegisterEpsAsync((provider, percent) =>
                    progress(T.Format("ProgressDownload", provider, percent)), token);
        }
        catch (FoundryLocalException) { token.ThrowIfCancellationRequested(); }

        var catalog = await manager.GetCatalogAsync(token);
        var speech = await PrepareModelAsync(catalog, SpeechModel, progress, token);
        File.WriteAllText(SpeechPrepared, speech.Id);
        return includeText
            ? $"{Label(speech)} · {Label(await PrepareModelAsync(catalog, TextModel, progress, token))}"
            : Label(speech);
    }

    private static async Task<IModel> PrepareModelAsync(ICatalog catalog, string alias, Action<string> progress, CancellationToken token)
    {
        var entry = await catalog.GetModelAsync(alias, token);
        var variants = entry?.Variants.OrderBy(m => DeviceRank(m.Info.Runtime?.DeviceType));
        IModel? preferred = null;
        var prepared = new HashSet<DeviceType?>();
        Exception? failure = null;
        if (variants is not null)
        {
            foreach (var model in variants)
            {
                token.ThrowIfCancellationRequested();
                var device = model.Info.Runtime?.DeviceType;
                if (prepared.Contains(device))
                    continue;
                try
                {
                    if (!await model.IsCachedAsync(token))
                        await model.DownloadAsync(percent => progress(T.Format("ProgressDownload", Label(model), percent)), token);
                    if (preferred is null)
                    {
                        progress(T.Format("ProgressLoad", Label(model)));
                        await model.LoadAsync(token);
                        await model.UnloadAsync(token);
                        preferred = model;
                    }
                    // Keep one fallback per device tier on disk for offline inference.
                    prepared.Add(device);
                }
                catch (FoundryLocalException error)
                {
                    token.ThrowIfCancellationRequested();
                    failure = error;
                }
            }
        }
        return preferred ?? throw new InvalidOperationException(T.Format("LocalModelUnavailable", alias), failure);
    }

    public async Task ReleaseModelsAsync(CancellationToken token)
    {
        // Let the setup process probe the preferred accelerator without competing
        // with a loaded fallback. The next dictation re-evaluates the prepared cache.
        await modelGate.WaitAsync(token);
        try
        {
            foreach (var alias in loaded.Keys.ToArray())
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    await loaded[alias].UnloadAsync(token);
                    loaded.Remove(alias);
                }
                catch (FoundryLocalException) { token.ThrowIfCancellationRequested(); }
            }
            failedVariants.Clear();
        }
        finally { modelGate.Release(); }
    }

    public async Task<string> VerifySpeechAsync(Action<string> progress, CancellationToken token)
    {
        var folder = Path.Combine(dataFolder, $"processing-{Guid.NewGuid():N}");
        if (!LocalPath.IsLocal(folder)) throw new IOException(T.Get("LocalDataRequired"));
        Directory.CreateDirectory(folder);
        try
        {
            var file = Path.Combine(folder, "probe.wav");
            using (var sample = typeof(LocalAi).Assembly.GetManifestResourceStream("Monoloque.SpeechCheck.wav")!)
            using (var output = File.Create(file))
                await sample.CopyToAsync(output, token);
            var start = System.Diagnostics.Stopwatch.StartNew();
            var result = await TranscribeAsync([file], "de", progress, token);
            if (!result.Text.Contains("dich", StringComparison.OrdinalIgnoreCase) ||
                !result.Text.Contains("erzähl", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(T.Get("SpeechCheckFailed"));
            return T.Format("SpeechCheckPassed", result.Engine, start.Elapsed.TotalSeconds);
        }
        finally
        {
            await ReleaseModelsAsync(CancellationToken.None);
            DraftStore.TryDeleteWork(folder);
        }
    }

    public async Task<(string Text, string Engine)> TranscribeAsync(
        IEnumerable<string> files, string language, Action<string> progress, CancellationToken token)
    {
        OfflinePolicy.RequireProtection();
        var parts = new List<string>();
        var engines = new List<string>();
        var native = RyzenSpeech.IsRyzenAi ? new RyzenSpeech(dataFolder) : null;
        var index = 0;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            index++;
            var accelerated = native is null ? null : await native.TryAsync(file, language, index, progress, token);
            var part = accelerated ?? await UseModelAsync(SpeechModel, progress, token, async model =>
            {
                var client = await model.GetAudioClientAsync(token);
                client.Settings.Language = string.IsNullOrEmpty(language) ? null : Language.SpeechCode(language);
                client.Settings.Temperature = 0;
                var engine = Label(model);
                progress(T.Format("ProgressSpeech", engine, index));
                return (Text: (await client.TranscribeAudioAsync(file, token)).Text, Engine: engine);
            });
            if (!string.IsNullOrWhiteSpace(part.Text))
                parts.Add(part.Text.Trim());
            if (!engines.Contains(part.Engine))
                engines.Add(part.Engine);
        }
        if (parts.Count == 0)
            throw new InvalidDataException(T.Get("NoSpeech"));
        var engineLabel = string.Join(" / ", engines);
        return (string.Join(" ", parts), native?.FallbackReason is { } reason ? engineLabel + " · " + reason : engineLabel);
    }

    public async Task<(string Text, string Engine)> TransformAsync(
        string text, string target, Action<string> progress, CancellationToken token)
    {
        OfflinePolicy.RequireProtection();
        string engine = "";
        var transformed = await TextProcessing.TransformAsync(text, target, (instruction, transcript) =>
            UseModelAsync(TextModel, progress, token, async model =>
            {
                engine = Label(model);
                progress(T.Format("ProgressTranslate", engine));
                var client = await model.GetChatClientAsync(token);
                client.Settings.Temperature = 0.15f;
                client.Settings.MaxTokens = 768;
                var response = await client.CompleteChatAsync(
                    [new ChatMessage { Role = "system", Content = instruction },
                     new ChatMessage { Role = "user", Content = transcript }], token);
                var choice = response.Choices?.FirstOrDefault();
                if (choice is null || choice.FinishReason is "length" or "content_filter")
                    throw new InvalidDataException(T.Get("ModelOutputError"));
                return choice.Message.Content ?? "";
            }));
        return (transformed, engine);
    }

    private Task<TResult> UseModelAsync<TResult>(string alias, Action<string> progress, CancellationToken token,
        Func<IModel, Task<TResult>> run) => RetryAcceleratorsAsync(
            () => GetCachedModelAsync(alias, progress, token), m => m.Info.Runtime?.DeviceType,
            run, async model =>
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
            }, token);

    internal static async Task<TResult> RetryAcceleratorsAsync<TModel, TResult>(
        Func<Task<TModel>> acquire, Func<TModel, DeviceType?> deviceOf, Func<TModel, Task<TResult>> run,
        Func<TModel, Task> reject, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            var model = await acquire();
            try { return await run(model); }
            catch (FoundryLocalException) when (!token.IsCancellationRequested && deviceOf(model) is DeviceType.NPU or DeviceType.GPU)
            {
                await reject(model);
            }
        }
    }

    private async Task<IModel> GetCachedModelAsync(string alias, Action<string> progress, CancellationToken token)
    {
        await modelGate.WaitAsync(token);
        try
        {
            if (loaded.TryGetValue(alias, out var existing))
                return existing;
            var cacheRoot = Path.Combine(dataFolder, "ai");
            if (!LocalPath.IsLocal(cacheRoot) || !Directory.Exists(cacheRoot))
                throw new InvalidOperationException(T.Format("LocalModelUnavailable", alias));

            var manager = await InitializeAsync(provisioning: false, token);
            var catalog = await manager.GetCatalogAsync(token);
            var cached = await catalog.GetCachedModelsAsync(token);
            Exception? failure = null;
            foreach (var model in cached.Where(m => m.Alias == alias && !failedVariants.Contains(m.Id))
                .OrderBy(m => DeviceRank(m.Info.Runtime?.DeviceType)))
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    progress(T.Format("ProgressLoad", Label(model)));
                    await model.LoadAsync(token);
                    return loaded[alias] = model;
                }
                catch (FoundryLocalException error)
                {
                    token.ThrowIfCancellationRequested();
                    failure = error;
                }
            }
            throw new InvalidOperationException(T.Format("LocalModelUnavailable", alias), failure);
        }
        finally { modelGate.Release(); }
    }

    private async Task<FoundryLocalManager> InitializeAsync(bool provisioning, CancellationToken token)
    {
        if (!FoundryLocalManager.IsInitialized)
        {
            var appData = Path.Combine(dataFolder, "ai");
            var logs = Path.Combine(dataFolder, provisioning ? "setup-logs" : "inference-logs");
            if (!LocalPath.IsLocal(Path.Combine(appData, "cache", "models")) || !LocalPath.IsLocal(logs) ||
                !LocalPath.IsLocal(SpeechPrepared))
                throw new IOException(T.Get("LocalDataRequired"));
            Environment.SetEnvironmentVariable("ORT_DISABLE_TELEMETRY", "1");
            Environment.SetEnvironmentVariable("ORT_TELEMETRY_DISABLED", "1");
            Environment.SetEnvironmentVariable("AZURE_TELEMETRY_DISABLE", "true");
            Environment.SetEnvironmentVariable("AZURE_TRACING_DISABLED", "true");
            var settings = new Dictionary<string, string> { ["DisableTelemetry"] = "true" };
            if (!provisioning)
            {
                // The SDK initializes a catalog even when GetCachedModelsAsync is the only caller.
                settings["AzureCatalogUri"] = "https://127.0.0.1:1/";
                settings["DisableRegionFallback"] = "true";
            }
            await FoundryLocalManager.CreateAsync(new Configuration
            {
                AppName = "Monoloque",
                AppDataDir = appData,
                LogsDir = logs,
                LogLevel = LogLevel.Fatal,
                AdditionalSettings = settings
            }, NullLogger.Instance, token);
        }
        return FoundryLocalManager.Instance;
    }

    internal static int DeviceRank(DeviceType? device) => device switch
    {
        DeviceType.NPU => 0, DeviceType.GPU => 1, DeviceType.CPU => 2, _ => 3
    };

    private static string Label(IModel model) =>
        $"{(model.Alias == SpeechModel ? "Whisper" : "Qwen")} / {model.Info.Runtime?.DeviceType}";

    public void Dispose()
    {
        if (FoundryLocalManager.IsInitialized)
            FoundryLocalManager.Instance.Dispose();
        modelGate.Dispose();
    }
}
