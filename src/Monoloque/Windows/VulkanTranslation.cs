using System.ComponentModel;
using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Monoloque.Core;

namespace Monoloque.Windows;

internal sealed partial class VulkanTranslation
{
    internal const string Model = "qwen2.5-1.5b-instruct-q4_k_m.gguf";
    internal const long ModelBytes = 1117320736;
    internal static string Worker => Path.Combine(AppContext.BaseDirectory, "engines", "translation", "llama-completion.exe");

    internal static bool Installed(string root)
    {
        var path = Path.Combine(WhisperSpeech.Cache(root), Model);
        return LocalPath.IsLocal(path) && new FileInfo(path) is { Exists: true, Length: ModelBytes } &&
            LocalPath.IsLocal(Worker) && File.Exists(Worker) &&
            new[] { "llama-completion-impl.dll", "llama-common.dll", "llama.dll", "ggml.dll", "ggml-base.dll",
                "ggml-cpu-x64.dll", "ggml-vulkan.dll", "libomp.dll" }
                .Select(name => Path.Combine(Path.GetDirectoryName(Worker)!, name))
                .All(file => LocalPath.IsLocal(file) && new FileInfo(file) is { Exists: true, Length: > 0 });
    }

    // Send the prompt through a per-user pipe. Only the launched process receives the transcript.
    internal static async Task<string> GenerateAsync(string root, string instruction, string transcript, CancellationToken token, bool writing)
    {
        token.ThrowIfCancellationRequested();
        OfflinePolicy.RequireProtection(Worker);
        var name = "Monoloque-translation-" + Guid.NewGuid().ToString("N");
        using var pipe = new NamedPipeServerStream(name, PipeDirection.Out, 1, PipeTransmissionMode.Byte,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly | PipeOptions.FirstPipeInstance);
        var info = new ProcessStartInfo(Worker)
        {
            WorkingDirectory = WhisperSpeech.Cache(root), UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var arg in new[] { "--offline", "-m", Model, "--device", "Vulkan0", "-ngl", "all", "--no-warmup",
            "-c", writing ? "8192" : "2048", "-n", writing ? "2048" : "768", "--temp", "0", "--no-conversation", "--no-display-prompt", "--color", "off",
            "-f", @"\\.\pipe\" + name })
            info.ArgumentList.Add(arg);
        foreach (var variable in info.Environment.Keys.Where(key => key.StartsWith("LLAMA_", StringComparison.OrdinalIgnoreCase) ||
            key.StartsWith("GGML_", StringComparison.OrdinalIgnoreCase)).ToArray())
            info.Environment.Remove(variable);
        using var process = Process.Start(info) ?? throw new InvalidOperationException(T.Get("TranslationHardware"));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(2));
        var cancel = timeout.Token;
        try
        {
            var output = process.StandardOutput.ReadToEndAsync(cancel);
            var device = ReadOffloadAsync(process.StandardError, cancel);
            var exited = process.WaitForExitAsync(cancel);
            var connected = pipe.WaitForConnectionAsync(cancel);
            if (await Task.WhenAny(connected, exited) != connected && !connected.IsCompletedSuccessfully)
                throw new InvalidOperationException(T.Get("TranslationHardware"));
            await connected;
            if (!GetNamedPipeClientProcessId(pipe.SafePipeHandle, out var client) || client != process.Id)
                throw new InvalidOperationException(T.Get("TranslationHardware"));
            var escaped = transcript.Replace("<|", "< |", StringComparison.Ordinal);
            var prompt = $"<|im_start|>system\n{instruction}<|im_end|>\n<|im_start|>user\n{escaped}<|im_end|>\n<|im_start|>assistant\n";
            await pipe.WriteAsync(Encoding.UTF8.GetBytes(prompt), cancel);
            pipe.Close();
            await exited;
            var text = (await output).Trim();
            const string end = "[end of text]";
            if (process.ExitCode != 0 || !await device || !text.EndsWith(end, StringComparison.Ordinal))
                throw new InvalidOperationException(T.Get("TranslationHardware"));
            return text[..^end.Length].Trim();
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException(T.Get("TranslationHardware"));
        }
        finally
        {
            timeout.Cancel();
            if (!process.HasExited)
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
            await process.WaitForExitAsync();
        }
    }

    private static async Task<bool> ReadOffloadAsync(StreamReader log, CancellationToken token)
    {
        var offloaded = false;
        while (await log.ReadLineAsync(token) is { } line)
            offloaded |= FullOffload().IsMatch(line);
        return offloaded;
    }

    [GeneratedRegex(@"\boffloaded ([1-9]\d*)/\1 layers to GPU\b", RegexOptions.CultureInvariant)]
    internal static partial Regex FullOffload();

    [DllImport("kernel32.dll")]
    private static extern bool GetNamedPipeClientProcessId(SafePipeHandle pipe, out uint processId);
}
