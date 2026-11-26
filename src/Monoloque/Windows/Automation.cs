using System.Diagnostics;
using System.IO.Pipes;
using System.Text;
using System.Text.Json;

namespace Monoloque.Windows;

internal sealed record AutomationReply(bool Ok, string Message, string? Json = null);

internal static class Automation
{
    private static string PipeName => $"Monoloque-{Process.GetCurrentProcess().SessionId}";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task ServeAsync(Func<string, Task<AutomationReply>> handle, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = new NamedPipeServerStream(PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token);
                using var reader = new StreamReader(server, Encoding.UTF8, leaveOpen: true);
                await using var writer = new StreamWriter(server, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
                using var readTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                readTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                var command = await reader.ReadLineAsync(readTimeout.Token);
                if (command is not null)
                {
                    var reply = await handle(command);
                    await writer.WriteLineAsync(JsonSerializer.Serialize(reply, JsonOptions).AsMemory(), token);
                }
            }
            catch (IOException) { }
            catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
        }
    }

    public static async Task<AutomationReply> RequestAsync(string action)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
        await client.ConnectAsync(4000, timeout.Token);
        await using var writer = new StreamWriter(client, new UTF8Encoding(false), leaveOpen: true) { AutoFlush = true };
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        await writer.WriteLineAsync(action.AsMemory(), timeout.Token);
        var line = await reader.ReadLineAsync(timeout.Token) ?? throw new IOException("Monoloque did not reply.");
        return JsonSerializer.Deserialize<AutomationReply>(line, JsonOptions) ?? throw new IOException("Invalid reply.");
    }

    public static string Export(Core.Dictation result) => JsonSerializer.Serialize(new
    {
        version = 1, text = result.Text, context = result.Context, clipboard = result.CopiedItems,
        screenshots = result.Screenshots, screenshotNote = result.ScreenshotNote, clipboardText = result.ClipboardText
    }, JsonOptions);

    public static bool ValidTarget(string path) =>
        Path.IsPathFullyQualified(path) && File.Exists(path) &&
        (Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".ps1");

    public static async Task RunTargetAsync(string path, string data)
    {
        if (!ValidTarget(path))
            throw new InvalidOperationException(Core.T.Get("BadAutomationTarget"));

        var isScript = Path.GetExtension(path).Equals(".ps1", StringComparison.OrdinalIgnoreCase);
        var info = new ProcessStartInfo
        {
            WorkingDirectory = Path.GetDirectoryName(path)!,
            FileName = isScript
                ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "powershell.exe") : path,
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            StandardInputEncoding = new UTF8Encoding(false)
        };
        if (isScript)
        {
            info.ArgumentList.Add("-NoProfile");
            info.ArgumentList.Add("-NonInteractive");
            info.ArgumentList.Add("-File");
            info.ArgumentList.Add(path);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException(Core.T.Get("BadAutomationTarget"));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.StandardInput.WriteAsync(data.AsMemory(), timeout.Token);
        process.StandardInput.Close();
    }
}
