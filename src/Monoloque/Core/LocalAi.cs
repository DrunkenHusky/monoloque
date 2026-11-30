using Betalgo.Ranul.OpenAI.ObjectModels.RequestModels;
using Microsoft.AI.Foundry.Local;
using Microsoft.Extensions.Logging.Abstractions;
using Monoloque.Windows;

namespace Monoloque.Core;

internal sealed record SpeechPart(string Text, string Engine, string Language);

internal sealed class LocalAi(string dataFolder) : IDisposable
{
    internal const string SpeechModel = "whisper-small";
    internal const string TextModel = "qwen2.5-1.5b";
    private readonly Dictionary<string, IModel> loaded = new();
    private readonly HashSet<string> failedVariants = [];
    private readonly HashSet<(string Alias, DeviceType Device)> unavailableDevices = [];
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
            unavailableDevices.Clear();
        }
        finally { modelGate.Release(); }
    }

    // Inspect installed files without loading model weights, opening the microphone or provisioning.
    public async Task<(bool Speech, bool Translation)> CheckInstallationAsync(bool medium, bool inspectTranslation, bool allowCpuTranslation, CancellationToken token, bool automaticLanguage = false)
    {
        token.ThrowIfCancellationRequested();
        OfflinePolicy.RequireProtection();
        var native = CreateSpeechSession(medium);
        var nativeSpeech = native?.HasProtectedWorker() == true;
        var speech = nativeSpeech;
        var translation = inspectTranslation && native is not null && VulkanTranslation.Installed(dataFolder) &&
            OfflinePolicy.IsProtected(VulkanTranslation.Worker);
        if (speech && (translation || !inspectTranslation)) return (true, translation);

        var cacheRoot = Path.Combine(dataFolder, "ai");
        if (!LocalPath.IsLocal(cacheRoot)) throw new IOException(T.Get("LocalDataRequired"));
        if (!Directory.Exists(cacheRoot)) return (speech, translation);
        try
        {
            var manager = await InitializeAsync(provisioning: false, token);
            var catalog = await manager.GetCatalogAsync(token);
            foreach (var model in await catalog.GetCachedModelsAsync(token))
            {
                token.ThrowIfCancellationRequested();
                if ((model.Alias != SpeechModel || speech) && (model.Alias != TextModel || !inspectTranslation || translation))
                    continue;
                if (medium && model.Alias == SpeechModel) continue;
                if (model.Alias == TextModel && !allowCpuTranslation && !Accelerated(model))
                    continue;
                if (await HasLocalModelAsync(model, token))
                {
                    if (model.Alias == SpeechModel) speech = true;
                    else translation = true;
                }
                if (speech && (translation || !inspectTranslation)) break;
            }
        }
        catch (FoundryLocalException) when (nativeSpeech && !token.IsCancellationRequested)
        {
            // Speech can still use the protected native worker even if Foundry text inventory fails.
        }
        token.ThrowIfCancellationRequested();
        if (automaticLanguage && speech && !nativeSpeech && !SpeechLanguage.Installed)
            throw new InvalidOperationException(T.Get("LanguageDetectorMissing"));
        return (speech, translation);
    }

    private static async Task<bool> HasLocalModelAsync(IModel model, CancellationToken token)
    {
        try { return HasLocalModelFiles(await model.GetPathAsync(token), token); }
        catch (FoundryLocalException) when (!token.IsCancellationRequested) { return false; }
    }

    internal static bool HasLocalModelFiles(string path, CancellationToken token)
    {
        if (!LocalPath.IsLocal(path) || !Directory.Exists(path))
            return false;

        var directories = new Stack<string>();
        directories.Push(path);
        var hasWeights = false;
        try
        {
            while (directories.TryPop(out var folder))
            {
                token.ThrowIfCancellationRequested();
                foreach (var item in Directory.EnumerateFileSystemEntries(folder))
                {
                    var attributes = File.GetAttributes(item);
                    if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Offline)) != 0)
                        return false;
                    if ((attributes & FileAttributes.Directory) != 0)
                        directories.Push(item);
                    else if (Path.GetExtension(item).Equals(".onnx", StringComparison.OrdinalIgnoreCase) &&
                        new FileInfo(item).Length > 0)
                        hasWeights = true;
                }
            }
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return false; }
        return hasWeights;
    }

    public async Task<string> VerifySpeechAsync(Action<string> progress, CancellationToken token, bool medium = false)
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
            var result = await TranscribeAsync([file], "de", progress, token, medium);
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

    internal RyzenSpeech? CreateSpeechSession(bool medium) => RyzenSpeech.IsRyzenAi ? new RyzenSpeech(dataFolder, medium) : null;

    public async Task<SpeechPart> TranscribeAsync(
        IEnumerable<string> files, string language, Action<string> progress, CancellationToken token,
        bool medium = false, RyzenSpeech? session = null, bool preferAccuracy = false)
    {
        OfflinePolicy.RequireProtection();
        var parts = new List<string>();
        var engines = new List<string>();
        var languages = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var native = session ?? CreateSpeechSession(medium);
        var index = 0;
        foreach (var file in files)
        {
            token.ThrowIfCancellationRequested();
            index++;
            var source = language;
            async Task<SpeechPart> ReadFoundry(IModel model)
            {
                if (source.Length == 0)
                {
                    progress(T.Get("ProgressLanguage"));
                    source = SpeechLanguage.Detect(file, token);
                }
                var client = await model.GetAudioClientAsync(token);
                client.Settings.Language = Language.SpeechCode(source);
                client.Settings.Temperature = 0;
                var engine = Label(model);
                progress(T.Format("ProgressSpeech", engine, index));
                var response = await client.TranscribeAudioAsync(file, token);
                return new SpeechPart(response.Text, engine, source);
            }

            Task<SpeechPart?> TryFoundry(DeviceType device) =>
                source.Length == 0 && !SpeechLanguage.Installed
                    ? Task.FromResult<SpeechPart?>(null)
                    : TryAcceleratedModelAsync(SpeechModel, device, progress, token, ReadFoundry);

            var part = native is null
                ? await UseModelAsync(SpeechModel, progress, token, ReadFoundry)
                : await native.TryAsync("npu", file, language, index, progress, token, preferAccuracy)
                    ?? await TryFoundry(DeviceType.NPU)
                    ?? await native.TryAsync("vulkan", file, language, index, progress, token, preferAccuracy)
                    ?? await TryFoundry(DeviceType.GPU)
                    ?? await UseModelAsync(SpeechModel, progress, token, ReadFoundry, DeviceType.CPU);
            if (!string.IsNullOrWhiteSpace(part.Text))
            {
                parts.Add(part.Text.Trim());
                var code = Language.Normalize(language.Length > 0 ? language : part.Language);
                if (code.Length > 0) languages.Add(code);
            }
            if (!engines.Contains(part.Engine))
                engines.Add(part.Engine);
        }
        if (parts.Count == 0)
            throw new InvalidDataException(T.Get("NoSpeech"));
        var engineLabel = string.Join(" / ", engines);
        return new(string.Join(" ", parts), native?.FallbackReason is { } reason ? engineLabel + " · " + reason : engineLabel,
            languages.Count > 1 ? "mul" : languages.FirstOrDefault() ?? "");
    }

    internal static bool Accelerated(IModel model) => model.Info.Runtime?.DeviceType is DeviceType.NPU or DeviceType.GPU;

    public async Task<(string Text, string Engine)> TransformAsync(
        string text, string target, Action<string> progress, CancellationToken token, bool allowCpu = true, WritingAction? action = null, string personalStyle = "")
    {
        OfflinePolicy.RequireProtection();
        string engine = "";
        var tryVulkan = RyzenSpeech.IsRyzenAi && VulkanTranslation.Installed(dataFolder);
        async Task<string> Generate(string instruction, string transcript)
        {
            async Task<string> ReadFoundry(IModel model)
            {
                engine = Label(model);
                progress(T.Format("ProgressTranslate", engine));
                var client = await model.GetChatClientAsync(token);
                client.Settings.Temperature = 0;
                client.Settings.MaxTokens = action is null ? 768 : 2048;
                var response = await client.CompleteChatAsync(
                    [new ChatMessage { Role = "system", Content = instruction },
                     new ChatMessage { Role = "user", Content = transcript }], token);
                var choice = response.Choices?.FirstOrDefault();
                if (choice is null || choice.FinishReason is "length" or "content_filter")
                    throw new InvalidDataException(T.Get("ModelOutputError"));
                return choice.Message.Content ?? "";
            }
            var accelerated = await TryAcceleratedModelAsync(TextModel, DeviceType.NPU, progress, token, ReadFoundry)
                ?? await TryAcceleratedModelAsync(TextModel, DeviceType.GPU, progress, token, ReadFoundry);
            if (accelerated is not null)
                return accelerated;
            if (tryVulkan)
            {
                try
                {
                    var translated = await VulkanTranslation.GenerateAsync(dataFolder, instruction, transcript, token, action is not null);
                    engine = "Qwen / Vulkan GPU";
                    progress(T.Format("ProgressTranslate", engine));
                    return translated;
                }
                catch (Exception ex) when (!token.IsCancellationRequested &&
                    ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
                { tryVulkan = false; }
            }
            if (!allowCpu) throw new InvalidOperationException(T.Get("TranslationHardware"));
            return await UseModelAsync(TextModel, progress, token, ReadFoundry, DeviceType.CPU);
        }
        if (action is null)
            return (await TextProcessing.TransformAsync(text, target, Generate), engine);

        // Compose a single document. Generating one email per audio chunk loses the addressee and context.
        var instruction = $"Writing task: {action.Prompt}\nPreferred writing style: {personalStyle}\n" +
            (target.Length == 0 ? "Write in the language of the dictated notes. " : $"Write in {target}. ") +
            "Use only the facts in the dictated notes. Keep names, negations, dates and speaker perspective. " +
            "Preserve requested paragraph breaks. Return only the finished document.";
        var document = (await Generate(instruction, text)).Trim();
        if (document.Length == 0) throw new InvalidDataException(T.Get("ModelOutputError"));
        return (document, engine);
    }

    private async Task<TResult?> TryAcceleratedModelAsync<TResult>(string alias, DeviceType device,
        Action<string> progress, CancellationToken token, Func<IModel, Task<TResult>> run) where TResult : class
    {
        token.ThrowIfCancellationRequested();
        if (unavailableDevices.Contains((alias, device)))
            return null;

        try { return await UseModelAsync(alias, progress, token, run, device); }
        catch (Exception error) when (!token.IsCancellationRequested && error is InvalidOperationException or FoundryLocalException)
        {
            unavailableDevices.Add((alias, device));
            return null;
        }
    }

    private Task<TResult> UseModelAsync<TResult>(string alias, Action<string> progress, CancellationToken token,
        Func<IModel, Task<TResult>> run, DeviceType? device = null) => RetryAcceleratorsAsync(
            () => GetCachedModelAsync(alias, progress, token, device), m => m.Info.Runtime?.DeviceType,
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

    private async Task<IModel> GetCachedModelAsync(string alias, Action<string> progress, CancellationToken token, DeviceType? device)
    {
        await modelGate.WaitAsync(token);
        try
        {
            if (loaded.TryGetValue(alias, out var existing) && MatchesDevice(existing, device))
                return existing;
            var cacheRoot = Path.Combine(dataFolder, "ai");
            if (!LocalPath.IsLocal(cacheRoot) || !Directory.Exists(cacheRoot))
                throw new InvalidOperationException(T.Format("LocalModelUnavailable", alias));

            var manager = await InitializeAsync(provisioning: false, token);
            var catalog = await manager.GetCatalogAsync(token);
            var cached = await catalog.GetCachedModelsAsync(token);
            Exception? failure = null;
            foreach (var model in cached.Where(m => m.Alias == alias && MatchesDevice(m, device) && !failedVariants.Contains(m.Id))
                .OrderBy(m => DeviceRank(m.Info.Runtime?.DeviceType)))
            {
                token.ThrowIfCancellationRequested();
                if (!await HasLocalModelAsync(model, token))
                    continue;
                try
                {
                    if (loaded.TryGetValue(alias, out existing))
                    {
                        await existing.UnloadAsync(token);
                        loaded.Remove(alias);
                    }
                    progress(T.Format("ProgressLoad", Label(model)));
                    await model.LoadAsync(token);
                    return loaded[alias] = model;
                }
                catch (FoundryLocalException error)
                {
                    token.ThrowIfCancellationRequested();
                    failedVariants.Add(model.Id);
                    failure = error;
                }
            }
            throw new InvalidOperationException(T.Format("LocalModelUnavailable", alias), failure);
        }
        finally { modelGate.Release(); }
    }

    private static bool MatchesDevice(IModel model, DeviceType? device) => device switch
    {
        null => true,
        DeviceType.CPU => !Accelerated(model),
        _ => model.Info.Runtime?.DeviceType == device
    };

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
