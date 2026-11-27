using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Monoloque.Core;

namespace Monoloque.Windows;

// Each dictation retries the NPU first. A failed device is skipped for the remaining chunks.
internal sealed class RyzenSpeech(string root)
{
    internal const string Model = "ggml-small-q5_1.bin";
    internal const string Encoder = "ggml-small-q5_1-encoder-vitisai.rai";
    internal static string Cache(string root) => Path.Combine(root, "amd-whisper");

    internal static bool IsRyzenAi => RuntimeInformation.ProcessArchitecture == Architecture.X64 &&
        Registry.GetValue(@"HKEY_LOCAL_MACHINE\HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString", "") is string cpu &&
        cpu.Contains("Ryzen AI", StringComparison.OrdinalIgnoreCase);

    private readonly Queue<string> backends = new(["npu", "vulkan"]);
    internal string? FallbackReason { get; private set; }

    public async Task<(string Text, string Engine)?> TryAsync(string wave, string language, int index,
        Action<string> progress, CancellationToken token)
    {
        while (backends.TryPeek(out var backend))
        {
            var exe = Path.Combine(AppContext.BaseDirectory, "engines", backend, "whisper-cli.exe");
            var model = Path.Combine(Cache(root), Model);
            var encoder = Path.Combine(Cache(root), Encoder);
            var label = backend == "npu" ? "Whisper / AMD NPU (Encoder) + CPU" : "Whisper / Vulkan GPU";
            if (!LocalPath.IsLocal(model) || !File.Exists(model) || !LocalPath.IsLocal(exe) || !File.Exists(exe) ||
                (backend == "npu" && (!LocalPath.IsLocal(encoder) || !File.Exists(encoder))))
                FallbackReason ??= T.Get("RyzenSetup");
            else
            {
                OfflinePolicy.RequireProtection(exe);
                progress(T.Format("ProgressLoad", label));
                try
                {
                    using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    timeout.CancelAfter(TimeSpan.FromMinutes(2));
                    var text = await RunAsync(exe, model, wave, language, backend, () =>
                        progress(T.Format("ProgressSpeech", label, index)), timeout.Token);
                    if (text is not null)
                        return (text, label);
                }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
                catch (Win32Exception) when (!token.IsCancellationRequested) { }
                FallbackReason ??= T.Get("RyzenUnavailable");
            }
            backends.Dequeue();
        }
        return null;
    }

    internal static bool IsActive(string backend, string message) => backend == "npu"
        ? message.EndsWith(": Vitis AI encoder model loaded", StringComparison.Ordinal) ||
          message.EndsWith(": Vitis AI encoder + cross projection model loaded", StringComparison.Ordinal)
        : message.StartsWith("whisper_backend_init_gpu: using Vulkan", StringComparison.Ordinal) &&
          message.EndsWith(" backend", StringComparison.Ordinal);

    private static async Task<string?> RunAsync(string exe, string model, string wave, string language,
        string backend, Action active, CancellationToken token)
    {
        var folder = Path.GetDirectoryName(wave)!;
        var prefix = $"asr-{Guid.NewGuid():N}";
        var transcript = Path.Combine(folder, prefix + ".txt");
        var info = new ProcessStartInfo(exe)
        {
            WorkingDirectory = folder, UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardError = true, RedirectStandardOutput = true
        };
        foreach (var arg in new[] { "-m", Path.GetRelativePath(folder, model), "-f", Path.GetFileName(wave),
            "-l", language.Length == 0 ? "auto" : Language.SpeechCode(language),
            "-bs", "1", "-bo", "1", "-nt", "-otxt", "-of", prefix })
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
                if (backend == "vulkan" && (line.Contains(": no GPU found", StringComparison.Ordinal) ||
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
            return (await File.ReadAllTextAsync(transcript, token)).Trim();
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
