using System.Globalization;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;
using Monoloque.Core;
using Monoloque.Windows;

namespace Monoloque;

public partial class SettingsWindow : Window
{
    private readonly Preferences original;
    private readonly bool hasKey;
    private readonly Action<Preferences, string?> apply;
    private bool autoCopyTouched;
    public bool PrepareRequested { get; private set; }

    internal SettingsWindow(Preferences prefs, bool hasKey, Action<Preferences, string?> apply)
    {
        InitializeComponent();
        original = prefs;
        this.hasKey = hasKey;
        this.apply = apply;
        VersionText.Text = typeof(SettingsWindow).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0];

        LanguageBox.ItemsSource = new[] { new Language("", "", T.Get("Auto")) }.Concat(Core.Language.Entries);
        LanguageBox.SelectedValue = prefs.Language;
        TargetBox.ItemsSource = new[] { new Language("", "", T.Get("Off")) }.Concat(Core.Language.Entries);
        TargetBox.SelectedValue = prefs.TargetLanguage;
        LoadMics(prefs.Microphone);
        LimitBox.Text = prefs.MaxMinutes.ToString(CultureInfo.InvariantCulture);
        PolishBox.IsChecked = prefs.Polish;
        CloudBox.IsChecked = prefs.UseCloud;
        ConsentBox.IsChecked = prefs.CloudConsent;
        KeyState.Text = hasKey ? T.Get("KeyStored") : "";
        DeleteKeyBox.IsEnabled = hasKey;

        TopBox.IsChecked = prefs.AlwaysOnTop;
        LoginBox.IsChecked = prefs.LaunchAtLogin;
        SoundsBox.IsChecked = prefs.Sounds;
        ThemeBox.ItemsSource = new Choice[] { new("system", T.Get("System")), new("light", T.Get("Light")), new("dark", T.Get("Dark")) };
        ThemeBox.SelectedValue = prefs.Theme;
        UiBox.ItemsSource = new Choice[] { new("system", T.Get("System")), new("de", "Deutsch"), new("en", "English") };
        UiBox.SelectedValue = prefs.UiLanguage;
        RecordKeyBox.Text = prefs.RecordShortcut;
        ShotKeyBox.Text = prefs.ScreenshotShortcut;
        HistoryKeyBox.Text = prefs.HistoryShortcut;
        MicPermissionBox.IsChecked = prefs.AllowMicrophone;
        ScreenPermissionBox.IsChecked = prefs.AllowScreenshots;
        AutoCopyBox.IsChecked = prefs.AutoCopy == "allow";
        AutoCopyBox.Checked += (_, _) => autoCopyTouched = true;
        AutoCopyBox.Unchecked += (_, _) => autoCopyTouched = true;

        ShotFolderBox.Text = prefs.ScreenshotFolder;
        CleanShotsBox.IsChecked = prefs.CleanScreenshots;
        SystemShotsBox.IsChecked = prefs.IncludeSystemScreenshots;
        SystemShotFolderBox.Text = string.IsNullOrEmpty(prefs.SystemScreenshotFolder)
            ? Desktop.WindowsScreenshots : prefs.SystemScreenshotFolder;
        ClipboardBox.IsChecked = prefs.IncludeClipboard;
        NoteBox.Text = prefs.Context;
        ShotNoteBox.Text = prefs.ScreenshotNote;
        AutomationBox.IsChecked = prefs.EnableAutomation;
        SendBox.Text = prefs.SendTo;
        HookBox.Text = prefs.AfterCopy;
    }

    private void LoadMics(string selected)
    {
        Microphone[] microphones;
        try { microphones = Windows.Microphone.List(); }
        catch (Exception error) when (error is System.Runtime.InteropServices.COMException or InvalidOperationException)
        {
            microphones = [new("", T.Get("DefaultMic"))];
        }

        MicrophoneBox.ItemsSource = microphones;
        MicrophoneBox.SelectedValue = microphones.Any(mic => mic.Id == selected) ? selected : "";
    }

    private void RefreshMics(object sender, RoutedEventArgs e) => LoadMics(MicrophoneBox.SelectedValue as string ?? "");

    private void ChooseShotFolder(object sender, RoutedEventArgs e)
    {
        if (SelectFolder(this, ShotFolderBox.Text) is { } selected)
            ShotFolderBox.Text = selected;
    }

    private void ChooseSystemShotFolder(object sender, RoutedEventArgs e)
    {
        if (SelectFolder(this, SystemShotFolderBox.Text) is { } selected)
            SystemShotFolderBox.Text = selected;
    }

    private void ChooseSendTarget(object sender, RoutedEventArgs e)
    {
        if (ChooseTarget() is { } selected)
            SendBox.Text = selected;
    }

    private void ChooseCopyHook(object sender, RoutedEventArgs e)
    {
        if (ChooseTarget() is { } selected)
            HookBox.Text = selected;
    }

    internal static string? SelectFolder(Window owner, string folder)
    {
        var dialog = new OpenFolderDialog
        {
            InitialDirectory = Directory.Exists(folder) ? folder : Desktop.Downloads,
            Title = T.Get("Choose")
        };
        return dialog.ShowDialog(owner) == true ? dialog.FolderName : null;
    }

    private string? ChooseTarget()
    {
        var dialog = new OpenFileDialog { Filter = "Automation (*.exe;*.ps1)|*.exe;*.ps1" };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }

    private void SaveClick(object sender, RoutedEventArgs e) => Save(prepare: false);
    private void PrepareClick(object sender, RoutedEventArgs e) => Save(prepare: true);

    private void Save(bool prepare)
    {
        var key = DeleteKeyBox.IsChecked == true ? "" :
            string.IsNullOrWhiteSpace(KeyBox.Password) ? null : KeyBox.Password.Trim();
        var wantCloud = CloudBox.IsChecked == true;
        if (wantCloud && (ConsentBox.IsChecked != true || (key is null ? !hasKey : key.Length == 0)))
        {
            ErrorText.Text = T.Get("ConsentRequired");
            return;
        }

        if (!int.TryParse(LimitBox.Text, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) || limit is < 1 or > 60)
        {
            ErrorText.Text = T.Get("InvalidLimit");
            return;
        }

        var value = original with
        {
            Language = LanguageBox.SelectedValue as string ?? "",
            TargetLanguage = TargetBox.SelectedValue as string ?? "",
            Microphone = MicrophoneBox.SelectedValue as string ?? "",
            MaxMinutes = limit,
            Polish = PolishBox.IsChecked == true,
            UseCloud = wantCloud,
            CloudConsent = ConsentBox.IsChecked == true,
            AlwaysOnTop = TopBox.IsChecked == true,
            LaunchAtLogin = LoginBox.IsChecked == true,
            Sounds = SoundsBox.IsChecked == true,
            Theme = ThemeBox.SelectedValue as string ?? "system",
            UiLanguage = UiBox.SelectedValue as string ?? "system",
            RecordShortcut = RecordKeyBox.Text.Trim(),
            ScreenshotShortcut = ShotKeyBox.Text.Trim(),
            HistoryShortcut = HistoryKeyBox.Text.Trim(),
            AllowMicrophone = MicPermissionBox.IsChecked == true,
            AllowScreenshots = ScreenPermissionBox.IsChecked == true,
            AutoCopy = autoCopyTouched ? AutoCopyBox.IsChecked == true ? "allow" : "deny" : original.AutoCopy,
            ScreenshotFolder = ShotFolderBox.Text,
            CleanScreenshots = CleanShotsBox.IsChecked == true,
            IncludeSystemScreenshots = SystemShotsBox.IsChecked == true,
            SystemScreenshotFolder = SystemShotFolderBox.Text,
            IncludeClipboard = ClipboardBox.IsChecked == true,
            Context = NoteBox.Text.Trim(),
            ScreenshotNote = ShotNoteBox.Text.Trim(),
            EnableAutomation = AutomationBox.IsChecked == true,
            SendTo = SendBox.Text.Trim().Trim('"'),
            AfterCopy = HookBox.Text.Trim().Trim('"')
        };

        if (new[] { value.SendTo, value.AfterCopy }.Any(path => path.Length > 0 && !Automation.ValidTarget(path)))
        {
            ErrorText.Text = T.Get("BadAutomationTarget");
            return;
        }

        if (!value.AllowScreenshots && value.IncludeSystemScreenshots)
        {
            if (original.AllowScreenshots)
                value.IncludeSystemScreenshots = false;
            else if (!Confirm("ScreenPrompt"))
                return;
            else
                value.AllowScreenshots = true;
        }
        if ((!original.IncludeClipboard && value.IncludeClipboard ||
             !original.IncludeSystemScreenshots && value.IncludeSystemScreenshots) && !Confirm("ClipboardPrompt"))
            return;

        try
        {
            apply(value, key);
            PrepareRequested = prepare;
            DialogResult = true;
        }
        catch (Exception error) when (error is FormatException or System.ComponentModel.Win32Exception or
            IOException or UnauthorizedAccessException or System.Security.Cryptography.CryptographicException)
        {
            ErrorText.Text = error.Message;
        }
    }

    private bool Confirm(string message) =>
        MessageBox.Show(this, T.Get(message), "Monoloque", MessageBoxButton.YesNo,
            MessageBoxImage.Question, MessageBoxResult.No) == MessageBoxResult.Yes;

    private void OpenMicSettingsClick(object sender, RoutedEventArgs e) => Desktop.OpenMicrophoneSettings();

    private void CaptureShortcut(object sender, KeyEventArgs e)
    {
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        var mods = Keyboard.Modifiers;
        if (mods == ModifierKeys.None && key is Key.Back or Key.Delete)
        {
            ((TextBox)sender).Clear();
            e.Handled = true;
            return;
        }
        if (key is Key.LeftAlt or Key.RightAlt or Key.LeftCtrl or Key.RightCtrl or Key.LeftShift or Key.RightShift or Key.LWin or Key.RWin)
        {
            e.Handled = true;
            return;
        }
        if (mods == ModifierKeys.None && key is not (>= Key.F1 and <= Key.F24))
            return;

        string[] labels = [ "Ctrl", "Alt", "Shift", "Win" ];
        ModifierKeys[] modifiers = [ ModifierKeys.Control, ModifierKeys.Alt, ModifierKeys.Shift, ModifierKeys.Windows ];
        var parts = labels.Where((_, index) => mods.HasFlag(modifiers[index])).Append(key.ToString());
        ((TextBox)sender).Text = string.Join("+", parts);
        e.Handled = true;
    }

    private sealed record Choice(string Id, string Label);
}
