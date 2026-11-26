using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Media;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using Color = System.Windows.Media.Color;
using Forms = System.Windows.Forms;

namespace Monoloque.Windows;

internal static class Desktop
{
    public const int HotkeyMessage = 0x0312;
    public const int ClipboardMessage = 0x031D;
    private const string ClipboardPrivacy = "ExcludeClipboardContentFromMonitorProcessing";
    private const string LoginKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    public static string Downloads => KnownFolder("374DE290-123F-4565-9164-39C4925E467B",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads"));
    public static string WindowsScreenshots => KnownFolder("B7BEDE81-DF94-4682-A7D8-57A52620B86F",
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots"));

    public static bool UsesLightTheme => (Registry.GetValue(
        @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize",
        "AppsUseLightTheme", 1) as int?) != 0;

    public static void LaunchAtLogin(bool enabled)
    {
        using var key = Registry.CurrentUser.OpenSubKey(LoginKey, writable: true);
        if (enabled)
            key?.SetValue("Monoloque", $"\"{Environment.ProcessPath}\" --background");
        else
            key?.DeleteValue("Monoloque", throwOnMissingValue: false);
    }

    public static bool MicrophoneBlocked
    {
        get
        {
            const string capability = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\microphone";
            return Denied(@"HKEY_LOCAL_MACHINE\" + capability) || Denied(@"HKEY_CURRENT_USER\" + capability) ||
                Denied(@"HKEY_CURRENT_USER\" + capability + @"\NonPackaged");
        }
    }

    private static bool Denied(string key) =>
        string.Equals(Registry.GetValue(key, "Value", null) as string, "Deny", StringComparison.OrdinalIgnoreCase);

    public static void OpenMicrophoneSettings() =>
        Process.Start(new ProcessStartInfo("ms-settings:privacy-microphone") { UseShellExecute = true })?.Dispose();

    public static void ProtectFromCapture(IntPtr window) => SetWindowDisplayAffinity(window, 0x11);

    public static void ListenToClipboard(IntPtr window, bool enabled)
    {
        if (enabled)
            AddClipboardFormatListener(window);
        else
            RemoveClipboardFormatListener(window);
    }

    public static async Task CopyAsync(string text, string[]? paths = null)
    {
        var data = new DataObject();
        if (paths is not null)
        {
            var files = new System.Collections.Specialized.StringCollection();
            files.AddRange(paths);
            data.SetFileDropList(files);
        }
        else
            data.SetText(text, TextDataFormat.UnicodeText);
        data.SetData(ClipboardPrivacy, new MemoryStream([1]));

        for (var retry = 0; ; retry++)
        {
            try
            {
                Clipboard.SetDataObject(data, copy: true);
                return;
            }
            catch (ExternalException) when (retry < 4)
            {
                await Task.Delay(80);
            }
        }
    }

    public static IDataObject? ReadClipboard()
    {
        if (ClipboardOwnerIsPasswordManager())
            return null;

        var data = Clipboard.GetDataObject();
        if (data is null)
            return null;

        foreach (var format in data.GetFormats(autoConvert: false))
        {
            if (format.Equals(ClipboardPrivacy, StringComparison.OrdinalIgnoreCase) ||
                format.Contains("Clipboard Viewer Ignore", StringComparison.OrdinalIgnoreCase) ||
                format.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                format.Contains("keepass", StringComparison.OrdinalIgnoreCase))
                return null;

            if (format is "CanIncludeInClipboardHistory" or "CanUploadToCloudClipboard")
            {
                var value = data.GetData(format, autoConvert: false);
                if (value is int flag && flag == 0)
                    return null;
                if (value is MemoryStream bytes && bytes.ToArray() is [0, 0, 0, 0])
                    return null;
                if (value is byte[] array && array is [0, 0, 0, 0])
                    return null;
            }
        }
        return data;
    }

    private static bool ClipboardOwnerIsPasswordManager()
    {
        GetWindowThreadProcessId(GetClipboardOwner(), out var owner);
        if (owner == 0)
            return false;
        try
        {
            using var process = Process.GetProcessById((int)owner);
            return process.ProcessName.ToLowerInvariant() is "keepass" or "keepassxc" or "1password" or "bitwarden" or "dashlane" or "enpass";
        }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or Win32Exception)
        {
            return false;
        }
    }

    public static BitmapSource CaptureScreen()
    {
        var area = Forms.Screen.FromPoint(Forms.Cursor.Position).Bounds;
        using var image = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(image))
            graphics.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size, CopyPixelOperation.SourceCopy);

        using var stream = new MemoryStream();
        image.Save(stream, System.Drawing.Imaging.ImageFormat.Png);
        stream.Position = 0;
        return DecodeImage(stream);
    }

    public static BitmapSource DecodeImage(Stream stream) =>
        BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);

    public static string PixelHash(BitmapSource bitmap)
    {
        var compatible = new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0);
        var stride = compatible.PixelWidth * 3;
        var pixels = new byte[checked(stride * compatible.PixelHeight)];
        compatible.CopyPixels(pixels, stride, 0);
        return $"{compatible.PixelWidth}x{compatible.PixelHeight}:{Convert.ToHexString(SHA256.HashData(pixels))}";
    }

    public static void SavePng(BitmapSource bitmap, string path)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var stream = File.Open(path, FileMode.CreateNew);
        encoder.Save(stream);
    }

    public static void Sound(bool enabled, bool warning = false)
    {
        if (enabled)
        {
            var sound = warning ? SystemSounds.Exclamation : SystemSounds.Asterisk;
            sound.Play();
        }
    }

    public static void SetTheme(string preference)
    {
        var light = preference == "light" || preference == "system" && UsesLightTheme;
        var colors = light
            ? new[] { "#F4FAF9", "#FFFFFF", "#DBE8E5", "#172C2B", "#425F5B", "#006552", "#FFFFFF", "#E0F3EE", "#AA2742" }
            : new[] { "#101C20", "#192A2D", "#2B4346", "#EAF8F4", "#A8C1BC", "#72E1C0", "#102524", "#233B3C", "#FF94A7" };
        string[] keys = ["Panel", "Surface", "Stroke", "Ink", "Muted", "Accent", "OnAccent", "Hover", "Error"];
        for (var index = 0; index < keys.Length; index++)
        {
            var brush = new SolidColorBrush((Color)System.Windows.Media.ColorConverter.ConvertFromString(colors[index]));
            brush.Freeze();
            Application.Current.Resources[keys[index]] = brush;
        }
    }

    private static string KnownFolder(string id, string fallback)
    {
        var folder = new Guid(id);
        var status = SHGetKnownFolderPath(ref folder, 0x4000, IntPtr.Zero, out var path);
        try { return status == 0 ? Marshal.PtrToStringUni(path) ?? fallback : fallback; }
        finally { Marshal.FreeCoTaskMem(path); }
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardOwner();

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetWindowDisplayAffinity(IntPtr window, uint affinity);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AddClipboardFormatListener(IntPtr window);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RemoveClipboardFormatListener(IntPtr window);
}

internal sealed class Hotkeys(IntPtr window) : IDisposable
{
    public const int Record = 1;
    public const int Screenshot = 2;
    public const int History = 3;
    private string[] current = ["", "", ""];

    public void Update(string record, string screenshot, string history)
    {
        string[] choices = [record, screenshot, history];
        if (choices.SequenceEqual(current))
            return;

        var requested = choices.Select(Parse).ToArray();
        var configured = requested.OfType<(uint Modifiers, uint Key)>().ToArray();
        if (configured.Distinct().Count() != configured.Length)
            throw new FormatException(Core.T.Get("IdenticalHotkeys"));

        var previous = current;
        Dispose();
        try
        {
            RegisterAll(requested);
            current = choices;
        }
        catch
        {
            Dispose();
            RegisterAll(previous.Select(Parse).ToArray());
            current = previous;
            throw;
        }
    }

    private void RegisterAll((uint Modifiers, uint Key)?[] shortcuts)
    {
        Register(Record, shortcuts[0]);
        Register(Screenshot, shortcuts[1]);
        Register(History, shortcuts[2]);
    }

    private static (uint Modifiers, uint Key)? Parse(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return null;

        var tokens = value.Split('+', StringSplitOptions.TrimEntries);
        uint modifiers = 0;
        foreach (var modifier in tokens.SkipLast(1))
        {
            modifiers |= modifier.ToLowerInvariant() switch
            {
                "alt" => 1u,
                "ctrl" or "control" => 2u,
                "shift" => 4u,
                "win" => 8u,
                _ => throw new FormatException(Core.T.Get("InvalidHotkey"))
            };
        }

        if (!Enum.TryParse<Key>(tokens[^1], ignoreCase: true, out var key) ||
            Enum.IsDefined(key) is false || char.IsDigit(tokens[^1].FirstOrDefault()) ||
            modifiers == 0 && key is not (>= Key.F1 and <= Key.F24))
            throw new FormatException(Core.T.Get("InvalidHotkey"));

        var virtualKey = KeyInterop.VirtualKeyFromKey(key);
        if (virtualKey == 0 || virtualKey is >= 0xA0 and <= 0xA5 or 0x10 or 0x11 or 0x12 or 0x5B or 0x5C)
            throw new FormatException(Core.T.Get("InvalidHotkey"));

        return (modifiers | 0x4000, (uint)virtualKey);
    }

    private void Register(int id, (uint Modifiers, uint Key)? combination)
    {
        if (combination is { } hotkey && !RegisterHotKey(window, id, hotkey.Modifiers, hotkey.Key))
            throw new Win32Exception(Core.T.Get("HotkeyUnavailable"));
    }

    public void Dispose()
    {
        UnregisterHotKey(window, Record);
        UnregisterHotKey(window, Screenshot);
        UnregisterHotKey(window, History);
        current = ["", "", ""];
    }

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnregisterHotKey(IntPtr window, int id);
}
