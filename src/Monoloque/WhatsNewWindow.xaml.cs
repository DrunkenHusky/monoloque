using System.Windows;
using System.Windows.Input;

namespace Monoloque;

public partial class WhatsNewWindow : Window
{
    private const string NotesResource = "Monoloque.ReleaseNotes.md";

    internal WhatsNewWindow(string version)
    {
        InitializeComponent();
        VersionLabel.Text = $"Monoloque {version}";
        using var stream = typeof(WhatsNewWindow).Assembly.GetManifestResourceStream(NotesResource)
            ?? throw new InvalidOperationException("The bundled release notes are missing.");
        using var reader = new StreamReader(stream);
        var heading = reader.ReadLine();
        var body = reader.ReadToEnd();
        var notes = heading?.StartsWith("Monoloque ", StringComparison.Ordinal) == true
            ? body.Trim()
            : (heading + "\n" + body).Trim();
        Changes.Text = string.Join("\n", notes.Replace("**", "", StringComparison.Ordinal).Split('\n')
            .Select(line => line.StartsWith("- ", StringComparison.Ordinal) ? "• " + line[2..] : line));
    }

    internal static bool IsUnseenVersion(Version current, string lastSeen)
    {
        var release = new Version(current.Major, current.Minor, Math.Max(0, current.Build));
        return !Version.TryParse(lastSeen, out var seen) || release > seen;
    }

    private void CloseClick(object sender, RoutedEventArgs e) => Close();

    private void KeepKeyboardActions(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape)
            return;

        e.Handled = true;
        Close();
    }
}
