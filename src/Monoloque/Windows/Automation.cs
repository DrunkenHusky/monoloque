using System.Diagnostics;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using System.Text.Json;
using Microsoft.Win32.SafeHandles;

namespace Monoloque.Windows;

internal sealed record AutomationReply(bool Ok, string Message, string? Json = null);

internal static class Automation
{
    private static readonly int SessionId = GetSessionId();
    private static string PipeName => $"Monoloque-{SessionId}";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly byte[] Newline = [(byte)'\n'];

    private static int GetSessionId()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    internal static PipeSecurity CreateSecurity()
    {
        using var identity = WindowsIdentity.GetCurrent();
        var owner = identity.User ?? throw new UnauthorizedAccessException();
        var security = new PipeSecurity();
        security.SetOwner(owner);
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        // A same-account SMB connection can otherwise satisfy a user-only pipe ACL.
        security.AddAccessRule(new PipeAccessRule(new SecurityIdentifier(WellKnownSidType.NetworkSid, null),
            PipeAccessRights.FullControl, AccessControlType.Deny));
        security.AddAccessRule(new PipeAccessRule(owner, PipeAccessRights.FullControl, AccessControlType.Allow));
        return security;
    }

    public static async Task ServeAsync(Func<string, Task<AutomationReply>> handle, CancellationToken token, string? pipeName = null)
    {
        var security = CreateSecurity();
        while (!token.IsCancellationRequested)
        {
            try
            {
                await using var server = NamedPipeServerStreamAcl.Create(pipeName ?? PipeName, PipeDirection.InOut, 1,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.FirstPipeInstance, 4096, 4096, security);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
                if (!GetNamedPipeClientSessionId(server.SafePipeHandle, out var clientSession) || clientSession != SessionId)
                    continue;
                try
                {
                    using var reader = new StreamReader(server, Encoding.UTF8, detectEncodingFromByteOrderMarks: false, leaveOpen: true);
                    using var ioTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                    ioTimeout.CancelAfter(TimeSpan.FromSeconds(5));
                    var command = await ReadLineAsync(reader, 16, ioTimeout.Token).ConfigureAwait(false);
                    if (command is not ("show" or "start" or "stop" or "screenshot" or "send"))
                        continue;
                    ioTimeout.CancelAfter(Timeout.InfiniteTimeSpan);
                    AutomationReply reply;
                    try { reply = await handle(command).ConfigureAwait(false); }
                    catch (Exception error) when (!token.IsCancellationRequested && error is
                        InvalidOperationException or IOException or UnauthorizedAccessException or
                        System.ComponentModel.Win32Exception or OperationCanceledException)
                    {
                        reply = new(false, Core.T.Get("AutomationFailed"));
                    }
                    ioTimeout.CancelAfter(TimeSpan.FromSeconds(10));
                    await JsonSerializer.SerializeAsync(server, reply, JsonOptions, ioTimeout.Token).ConfigureAwait(false);
                    await server.WriteAsync(Newline, ioTimeout.Token).ConfigureAwait(false);
                }
                catch (IOException) { }
                catch (OperationCanceledException) when (!token.IsCancellationRequested) { }
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            {
                // Another open instance can be finishing its reply. Avoid spinning on a reserved name.
                await Task.Delay(250, token).ConfigureAwait(false);
            }
        }
    }

    public static async Task<AutomationReply> RequestAsync(string action, string? pipeName = null)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        await using var client = new NamedPipeClientStream(".", pipeName ?? PipeName, PipeDirection.InOut,
            PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
        await client.ConnectAsync(4000, timeout.Token).ConfigureAwait(false);
        using (var identity = WindowsIdentity.GetCurrent())
        {
            var owner = client.GetAccessControl().GetOwner(typeof(SecurityIdentifier));
            if (owner is null || !owner.Equals(identity.User))
                throw new UnauthorizedAccessException();
        }
        await client.WriteAsync(Encoding.UTF8.GetBytes(action + "\n"), timeout.Token).ConfigureAwait(false);
        using var reader = new StreamReader(client, Encoding.UTF8, leaveOpen: true);
        var line = await ReadLineAsync(reader, 32 * 1024 * 1024, timeout.Token).ConfigureAwait(false);
        try
        {
            return JsonSerializer.Deserialize<AutomationReply>(line, JsonOptions) ?? throw new IOException("Invalid reply.");
        }
        catch (JsonException error) { throw new IOException("Invalid reply.", error); }
    }

    private static async Task<string> ReadLineAsync(StreamReader reader, int maximum, CancellationToken token)
    {
        var line = new StringBuilder();
        var buffer = new char[Math.Min(4096, maximum + 1)];
        while (true)
        {
            var count = await reader.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false);
            if (count == 0)
                throw new EndOfStreamException();
            var newline = Array.IndexOf(buffer, '\n', 0, count);
            var length = newline >= 0 ? newline : count;
            if (length > maximum - line.Length)
                throw new IOException("Invalid message length.");
            line.Append(buffer, 0, length);
            if (newline >= 0)
                return line.ToString().TrimEnd('\r');
        }
    }

    public static string Export(Core.Dictation result) => JsonSerializer.Serialize(new
    {
        version = 1, text = result.Text, context = result.Context, clipboard = result.CopiedItems,
        screenshots = result.Screenshots, screenshotNote = result.ScreenshotNote, clipboardText = result.ClipboardText
    }, JsonOptions);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetNamedPipeClientSessionId(SafePipeHandle pipe, out uint sessionId);
}
