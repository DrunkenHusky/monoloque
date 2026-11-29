using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using Monoloque.Core;

namespace Monoloque.Windows;

internal static class ModelSetup
{
    private const string HelperName = "Monoloque.ModelSetup.exe";
    private const string ProgressPrefix = "PROGRESS ";
    private const string ReadyPrefix = "READY ";
    private const int MaxLineLength = 512;

    internal static bool IsHelperProcess =>
        string.Equals(Path.GetFileName(Environment.ProcessPath), HelperName, StringComparison.OrdinalIgnoreCase);

    // This entry point receives no recordings, preferences, cache paths or other input from the UI.
    public static async Task<int> RunHostAsync(string[] args)
    {
        if (!IsHelperProcess || args is not ["--prepare" or "--prepare-ryzen" or "--prepare-medium" or "--prepare-speech" or "--prepare-speech-medium"])
            return 2;

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Monoloque");
        if (!LocalPath.IsLocal(Path.Combine(root, "ai")))
            return 1;
        try
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            Directory.CreateDirectory(root);
            using var lease = LocalPath.LockFile(Path.Combine(root, "model-setup.lock"));
            using var local = new LocalAi(root);
            var outputLock = new object();
            var lastUpdate = Stopwatch.StartNew();
            var firstUpdate = true;
            void Report(string message)
            {
                lock (outputLock)
                {
                    if (!firstUpdate && lastUpdate.ElapsedMilliseconds < 160)
                        return;
                    firstUpdate = false;
                    lastUpdate.Restart();
                    Console.WriteLine(ProgressPrefix + SafeLine(message));
                }
            }

            var medium = args[0].EndsWith("-medium", StringComparison.Ordinal);
            var translation = !args[0].StartsWith("--prepare-speech", StringComparison.Ordinal);
            if (args is ["--prepare-ryzen"] || RyzenSpeech.IsRyzenAi)
                await RyzenModelSetup.PrepareAsync(root, medium, translation, Report, CancellationToken.None);
            if (args is ["--prepare-ryzen"])
                return 0;
            var label = await local.PrepareAsync(translation, Report, CancellationToken.None);
            Console.WriteLine(ReadyPrefix + SafeLine(RyzenSpeech.IsRyzenAi ? "AMD Whisper · " + label : label));
            return 0;
        }
        catch (Exception)
        {
            return 1;
        }
    }

    private static string SafeLine(string value) =>
        new(value.Take(MaxLineLength - ProgressPrefix.Length).Select(c => char.IsControl(c) ? ' ' : c).ToArray());

    internal static (bool Medium, bool Text) RequiredModels(Draft selected, Draft? recovery) =>
        (selected.MediumSpeech || recovery?.MediumSpeech == true, selected.NeedsTextModel || recovery?.NeedsTextModel == true);

    public static async Task<string> PrepareAsync(bool medium, bool translation, Action<string> progress, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var path = Path.Combine(AppContext.BaseDirectory, HelperName);
        if (!LocalPath.IsLocal(path) || !File.Exists(path))
            throw new FileNotFoundException(T.Get("SetupHostMissing"));
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = AppContext.BaseDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardOutputEncoding = Encoding.UTF8
        };
        info.ArgumentList.Add((translation ? "--prepare" : "--prepare-speech") + (medium ? "-medium" : ""));
        using var child = Process.Start(info) ?? throw new InvalidOperationException(T.Get("SetupFailed"));
        // Redirected pipe reads on Windows can stay blocked until the child writes again.
        // Terminate it immediately on cancellation to unblock the reader as well.
        using var cancellation = token.Register(() => Stop(child));
        try
        {
            child.StandardInput.Close();
            string? label = null;
            var line = new StringBuilder(MaxLineLength);
            var buffer = new char[1024];
            bool oversized = false;
            int count;
            while ((count = await child.StandardOutput.ReadAsync(buffer.AsMemory(), token).ConfigureAwait(false)) != 0)
            {
                for (int index = 0; index < count; index++)
                {
                    var c = buffer[index];
                    if (c == '\n')
                    {
                        if (!oversized)
                        {
                            var message = line.ToString();
                            if (message.StartsWith(ProgressPrefix, StringComparison.Ordinal))
                                progress(message[ProgressPrefix.Length..]);
                            else if (message.StartsWith(ReadyPrefix, StringComparison.Ordinal))
                                label = message[ReadyPrefix.Length..];
                        }
                        line.Clear();
                        oversized = false;
                    }
                    else if (c != '\r' && !oversized)
                    {
                        if (line.Length < MaxLineLength) line.Append(c);
                        else oversized = true;
                    }
                }
            }
            await child.WaitForExitAsync(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return child.ExitCode == 0 && !string.IsNullOrWhiteSpace(label)
                ? label : throw new InvalidOperationException(T.Get("SetupFailed"));
        }
        finally
        {
            Stop(child);
            await child.WaitForExitAsync().ConfigureAwait(false);
        }
    }

    private static void Stop(Process child)
    {
        try { if (!child.HasExited) child.Kill(entireProcessTree: true); }
        catch (InvalidOperationException) when (child.HasExited) { }
        catch (Win32Exception) when (child.HasExited) { }
    }
}
