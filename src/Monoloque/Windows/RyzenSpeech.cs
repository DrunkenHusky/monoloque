using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Monoloque.Core;

namespace Monoloque.Windows;

// LocalAi chooses the device tier. A failed native backend is skipped for the remaining chunks.
internal sealed class RyzenSpeech(string root, bool medium = false)
{
    internal const string Model = "ggml-small-q5_1.bin";
    internal const string Encoder = "ggml-small-q5_1-encoder-vitisai.rai";
    internal const long ModelBytes = 190085487;
    internal const long EncoderBytes = 123362428;
    internal const string MediumModel = "ggml-medium-q5_0.bin";
    internal const string MediumEncoder = "ggml-medium-q5_0-encoder-vitisai.rai";
    internal const long MediumModelBytes = 539212467;
    internal const long MediumEncoderBytes = 358710712;
    private string ModelFile(bool useMedium) => Path.Combine(Cache(root), useMedium ? MediumModel : Model);
    internal static string Cache(string root) => Path.Combine(root, "amd-whisper");

    internal static bool IsRyzenAi => RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") is string cpu &&
        cpu.Contains("Ryzen AI", StringComparison.OrdinalIgnoreCase);

    private static readonly string[] Backends = ["npu", "vulkan"];
    private readonly HashSet<(string Backend, bool Medium)> failedBackends = [];
    internal string? FallbackReason { get; private set; }

    internal bool HasProtectedWorker() =>
        Backends.Select(backend => InstalledWorker(backend, medium)).Any(exe => exe is not null && OfflinePolicy.IsProtected(exe));

    private string? InstalledWorker(string backend, bool useMedium)
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "engines", backend);
        var exe = Path.Combine(folder, "whisper-cli.exe");
        if (!HasFile(ModelFile(useMedium), useMedium ? MediumModelBytes : ModelBytes) ||
            (backend == "npu" && !HasFile(Path.Combine(Cache(root), useMedium ? MediumEncoder : Encoder), useMedium ? MediumEncoderBytes : EncoderBytes)))
            return null;
        foreach (var name in new[] { "whisper-cli.exe", "whisper.dll", "ggml.dll", "ggml-cpu.dll", "ggml-base.dll",
            backend == "npu" ? "flexmlrt.dll" : "ggml-vulkan.dll" })
            if (!HasFile(Path.Combine(folder, name))) return null;
        return exe;
    }

    private static bool HasFile(string path, long? expectedSize = null)
    {
        if (!LocalPath.IsLocal(path)) return false;
        var file = new FileInfo(path);
        return file.Exists && (expectedSize is long size ? file.Length == size : file.Length > 0);
    }

    public async Task<SpeechPart?> TryAsync(string backend, string wave, string language, int index,
        Action<string> progress, CancellationToken token, bool preferAccuracy)
    {
        token.ThrowIfCancellationRequested();
        // Reuse an already prepared Medium model within the same device tier.
        // Keep the Small NPU path ahead of a Medium GPU when only Small fits the NPU.
        if (preferAccuracy && !medium && !failedBackends.Contains((backend, true)))
        {
            var preparedMedium = InstalledWorker(backend, useMedium: true);
            if (preparedMedium is not null &&
                await TryModelAsync(backend, preparedMedium, useMedium: true) is { } accurate)
                return accurate;
            failedBackends.Add((backend, true));
        }
        if (failedBackends.Contains((backend, medium)))
            return null;

        var part = await TryModelAsync(backend, InstalledWorker(backend, medium), medium);
        if (part is null)
            failedBackends.Add((backend, medium));
        return part;

        async Task<SpeechPart?> TryModelAsync(string device, string? exe, bool useMedium)
        {
            if (exe is null)
            {
                FallbackReason ??= T.Get("RyzenSetup");
                return null;
            }
            if (!OfflinePolicy.IsProtected(exe))
            {
                FallbackReason ??= T.Get("FirewallRequired");
                return null;
            }
            var label = (useMedium ? "Whisper Medium" : "Whisper Small") +
                (device == "npu" ? " / AMD NPU (Encoder) + CPU" : " / Vulkan GPU");
            progress(T.Format("ProgressLoad", label));
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromMinutes(2));
                var result = await RunAsync(exe, ModelFile(useMedium), wave, language, device, () =>
                    progress(T.Format("ProgressSpeech", label, index)), timeout.Token, preferAccuracy);
                if (result is not null)
                    return new(result.Value.Text, label, result.Value.Language);
            }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            catch (Exception error) when (!token.IsCancellationRequested &&
                error is Win32Exception or IOException or InvalidDataException or System.Text.Json.JsonException) { }
            FallbackReason ??= T.Get("RyzenUnavailable");
            return null;
        }
    }

    internal static bool IsActive(string backend, string message) => backend == "npu"
        ? message.EndsWith(": Vitis AI encoder model loaded", StringComparison.Ordinal) ||
          message.EndsWith(": Vitis AI encoder + cross projection model loaded", StringComparison.Ordinal)
        : message.StartsWith("whisper_backend_init_gpu: using Vulkan", StringComparison.Ordinal) &&
          message.EndsWith(" backend", StringComparison.Ordinal);

    private static async Task<(string Text, string Language)?> RunAsync(string exe, string model, string wave, string language,
        string backend, Action active, CancellationToken token, bool preferAccuracy)
    {
        var folder = Path.GetDirectoryName(wave)!;
        var prefix = $"asr-{Guid.NewGuid():N}";
        var transcript = Path.Combine(folder, prefix + ".json");
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        var candidates = preferAccuracy ? "5" : "1";
        foreach (var arg in new[] { "-m", Path.GetRelativePath(folder, model), "-f", Path.GetFileName(wave),
            "-l", language.Length == 0 ? "auto" : Language.SpeechCode(language),
            "-bs", candidates, "-bo", candidates, "-nt", "-oj", "-of", prefix })
            info.ArgumentList.Add(arg);
        // AMD's Windows NPU driver installs its XRT userspace runtime here on Ryzen AI PCs.
        var driver = Path.Combine(Environment.SystemDirectory, "AMD");
        if (backend == "npu" && Directory.Exists(driver))
            info.Environment["PATH"] = driver + ";" + info.Environment["PATH"];
        info.Environment.Remove("GGML_BACKEND_PATH");
        info.Environment.Remove("OVERRIDE_VITISAI_MODEL_PATH");
        info.Environment.Remove("WHISPER_ARG_DEVICE");
        using var process = Process.Start(info) ?? throw new InvalidOperationException(T.Get("RyzenUnavailable"));
        try
        {
            var drain = process.StandardOutput.BaseStream.CopyToAsync(Stream.Null);
            var confirmed = false;
            while (await process.StandardError.ReadLineAsync(token) is { } line)
            {
                if (!confirmed && IsActive(backend, line))
                {
                    confirmed = true;
                    active();
                }
                if (backend == "npu" && (line.Contains(": failed to load Vitis AI model", StringComparison.Ordinal) ||
                    line.Contains(": failed to acquire Vitis AI I/O tensors", StringComparison.Ordinal)) ||
                    backend == "vulkan" && (line.Contains(": no GPU found", StringComparison.Ordinal) ||
                    line.Contains(": failed to initialize Vulkan", StringComparison.Ordinal)))
                {
                    confirmed = false;
                    break;
                }
            }
            if (!confirmed) return null;
            await process.WaitForExitAsync(token);
            await drain;
            if (process.ExitCode != 0 || !File.Exists(transcript)) return null;
            using var stream = File.OpenRead(transcript);
            using var json = await System.Text.Json.JsonDocument.ParseAsync(stream, cancellationToken: token);
            var result = json.RootElement;
            if (result.ValueKind != System.Text.Json.JsonValueKind.Object ||
                !result.TryGetProperty("transcription", out var segments) ||
                segments.ValueKind != System.Text.Json.JsonValueKind.Array)
                return null;
            var text = new System.Text.StringBuilder();
            foreach (var segment in segments.EnumerateArray())
            {
                if (segment.ValueKind != System.Text.Json.JsonValueKind.Object ||
                    !segment.TryGetProperty("text", out var value) || value.ValueKind != System.Text.Json.JsonValueKind.String)
                    return null;
                text.Append(value.GetString());
            }
            var detected = result.TryGetProperty("result", out var metadata) &&
                metadata.ValueKind == System.Text.Json.JsonValueKind.Object &&
                metadata.TryGetProperty("language", out var code) &&
                code.ValueKind == System.Text.Json.JsonValueKind.String ? code.GetString() : null;
            // A worker without language metadata cannot safely feed automatic translation.
            if (language.Length == 0 && string.IsNullOrWhiteSpace(detected)) return null;
            return (text.ToString().Trim(), detected ?? language);
        }
        finally
        {
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            }
            await process.WaitForExitAsync();
            DraftStore.TryDelete(transcript);
        }
    }
}
