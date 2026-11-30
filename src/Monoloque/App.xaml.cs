using System.Runtime.InteropServices;
using System.Windows;
using Monoloque.Windows;

namespace Monoloque;

public partial class App : Application;

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        if (ModelSetup.IsHelperProcess)
            return ModelSetup.RunHostAsync(args).GetAwaiter().GetResult();
        if (ReleaseUpdate.IsHelperProcess)
            return UpdateHost.RunAsync(args).GetAwaiter().GetResult();

        var app = new App();
        app.InitializeComponent();
        if (args is ["--verify-offline-policy"])
        {
            try { OfflinePolicy.RequireProtection(); return 0; }
            catch (InvalidOperationException) { return 1; }
        }
        if (args is ["--smoke-test", var report])
            return Core.LocalPath.IsLocal(report) ? SmokeTest.Run(report) : 2;
        if (args is ["--model-test", var modelReport, var sample, var cacheDirectory])
            return Core.LocalPath.IsLocal(modelReport) && Core.LocalPath.IsLocal(cacheDirectory) && Core.MediaImport.Accepts(sample)
                ? SmokeTest.RunModels(modelReport, cacheDirectory, sample) : 2;
        if (args is ["--model-test", var questionReport, var speechSample, var cache, var question])
            return Core.LocalPath.IsLocal(questionReport) && Core.LocalPath.IsLocal(cache) &&
                Core.MediaImport.Accepts(speechSample) && Core.MediaImport.Accepts(question)
                ? SmokeTest.RunModels(questionReport, cache, speechSample, question) : 2;
        if (args is ["--capture-previews", var previews])
            return Core.LocalPath.IsLocal(previews) ? AppPreviews.Export(previews) : 2;

        var background = args is ["--background"];
        var updated = args is ["--updated"];
        var action = args.Length is 2 or 4 && args[0] == "--action" ? args[1] : null;
        var output = args.Length == 4 && args[2] == "--output" ? args[3] : null;
        if (args.Length > 0 && !background && !updated &&
            (action is not ("show" or "start" or "stop" or "screenshot" or "send") ||
                args.Length == 4 && (output is null || action != "send")))
            return 2;

        if (output is not null)
        {
            try { output = Path.GetFullPath(output); }
            catch (Exception error) when (error is ArgumentException or IOException or NotSupportedException) { return 2; }
            if (!Core.LocalPath.IsLocal(output))
                return 2;
        }

        using var mutex = new Mutex(true, @"Local\Monoloque", out var first);
        if (!first)
            return background ? 0 : Forward(action ?? "show", output);
        if (action is "start" or "stop" or "screenshot" or "send")
            return 1;

        var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Monoloque");
        if (!Core.LocalPath.IsLocal(root))
        {
            if (!background)
            {
                Core.T.Apply("system");
                MessageBox.Show(Core.T.Get("LocalDataRequired"), "Monoloque", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return 1;
        }
        try
        {
            Directory.CreateDirectory(root);
            // The named mutex and command pipe are per desktop session. Recovery data is
            // per user, including when the same account signs in through Remote Desktop.
            using var profile = Core.LocalPath.LockFile(Path.Combine(root, "profile.lock"));
            var panel = new Panel(root, updated: updated);
            app.MainWindow = panel;
            panel.StartServices();
            if (!background)
                panel.ShowPanel(activate: updated);
            return app.Run();
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or
            System.Security.Cryptography.CryptographicException)
        {
            if (!background)
            {
                Core.T.Apply("system");
                MessageBox.Show(Core.T.Get("ProfileUnavailable"), "Monoloque", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            return 1;
        }
    }

    private static int Forward(string action, string? output)
    {
        try
        {
            var reply = Automation.RequestAsync(action).GetAwaiter().GetResult();
            if (reply.Ok && reply.Json is not null)
            {
                if (output is null)
                {
                    AttachConsole(uint.MaxValue);
                    Console.WriteLine(reply.Json);
                }
                else if (Core.LocalPath.IsLocal(output))
                    File.WriteAllText(output, reply.Json);
                else
                    return 2;
            }
            else if (!reply.Ok && reply.Message.Length > 0)
            {
                AttachConsole(uint.MaxValue);
                Console.Error.WriteLine(reply.Message);
            }
            return reply.Ok ? 0 : 1;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or TimeoutException or OperationCanceledException)
        {
            return 1;
        }
    }

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AttachConsole(uint processId);
}
