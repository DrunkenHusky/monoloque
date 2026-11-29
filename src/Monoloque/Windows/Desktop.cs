using System.Buffers.Binary;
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
        using var key = enabled ? Registry.CurrentUser.CreateSubKey(LoginKey) :
            Registry.CurrentUser.OpenSubKey(LoginKey, writable: true);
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

    public static bool CanUseLocalClipboard
    {
        get
        {
            if (SystemParameters.IsRemoteSession)
                return false;
            // WTSClientProtocolType also identifies remote sessions under RemoteFX.
            var available = WTSQuerySessionInformation(IntPtr.Zero, -1, 16, out var data, out var size);
            try { return available && size >= 2 && data != IntPtr.Zero && Marshal.ReadInt16(data) == 0; }
            finally { if (data != IntPtr.Zero) WTSFreeMemory(data); }
        }
    }

    public static string ClipboardError => Core.T.Get(CanUseLocalClipboard ? "ClipboardError" : "RemoteClipboard");

    public static DataObject ClipboardPayload(string text, string[]? paths = null)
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
        data.SetData(ClipboardPrivacy, new MemoryStream([1, 0, 0, 0]));
        data.SetData("CanIncludeInClipboardHistory", new MemoryStream([0, 0, 0, 0]));
        data.SetData("CanUploadToCloudClipboard", new MemoryStream([0, 0, 0, 0]));

        return data;
    }

    public static async Task CopyAsync(string text, string[]? paths = null)
    {
        var data = ClipboardPayload(text, paths);
        for (var retry = 0; ; retry++)
        {
            if (!CanUseLocalClipboard)
                throw new ExternalException(Core.T.Get("RemoteClipboard"));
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

    public static void ProtectTextCopy(Window window)
    {
        // WPF's built-in Ctrl+C and context-menu commands otherwise bypass our flags.
        CommandManager.AddPreviewExecutedHandler(window, async (_, args) =>
        {
            if (args.Command != ApplicationCommands.Copy && args.Command != ApplicationCommands.Cut ||
                args.OriginalSource is not System.Windows.Controls.TextBox box)
                return;
            args.Handled = true;
            var selected = box.SelectedText;
            var start = box.SelectionStart;
            var cut = args.Command == ApplicationCommands.Cut;
            if (selected.Length == 0 || cut && box.IsReadOnly)
                return;
            try
            {
                await CopyAsync(selected);
                if (cut && !box.IsReadOnly && box.SelectionStart == start && box.SelectedText == selected)
                    box.SelectedText = "";
            }
            catch (ExternalException)
            {
                MessageBox.Show(window, ClipboardError, "Monoloque", MessageBoxButton.OK, MessageBoxImage.Information);
            }
        });
    }

    public static uint ClipboardSequence => GetClipboardSequenceNumber();

    // Read Windows' DWORD flags natively. A clipboard producer can register arbitrary
    // formats, none of which should be deserialized as a CLR object.
    private static bool ClipboardFlagsAllowRead()
    {
        if (!OpenClipboard(IntPtr.Zero))
            throw new ExternalException("Clipboard busy.");
        try
        {
            foreach (var name in new[] { "CanIncludeInClipboardHistory", "CanUploadToCloudClipboard" })
            {
                var format = RegisterClipboardFormat(name);
                if (!IsClipboardFormatAvailable(format))
                    continue;
                var handle = GetClipboardData(format);
                if (handle == IntPtr.Zero || GlobalSize(handle) < 4)
                    return false;
                var pointer = GlobalLock(handle);
                if (pointer == IntPtr.Zero)
                    return false;
                try { if (Marshal.ReadInt32(pointer) != 1) return false; }
                finally { GlobalUnlock(handle); }
            }
            return true;
        }
        finally { CloseClipboard(); }
    }

    public static bool ClipboardFormatFits(uint sequence, uint format, uint maxBytes)
    {
        if (!OpenClipboard(IntPtr.Zero))
            throw new ExternalException("Clipboard busy.");
        try
        {
            if (sequence != ClipboardSequence || !IsClipboardFormatAvailable(format))
                return false;
            var size = GlobalSize(GetClipboardData(format));
            return size > 0 && size <= maxBytes;
        }
        finally { CloseClipboard(); }
    }

    public static bool ClipboardBitmapFits(uint sequence)
    {
        if (!OpenClipboard(IntPtr.Zero))
            throw new ExternalException("Clipboard busy.");
        try
        {
            if (sequence != ClipboardSequence || !IsClipboardFormatAvailable(2))
                return false;
            // Validate the packed DIB before asking WPF to convert it into pixels.
            var handle = GetClipboardData(8);
            if (handle == IntPtr.Zero || GlobalSize(handle) is < 40 or > 160_001_024)
                return false;
            var pointer = GlobalLock(handle);
            if (pointer == IntPtr.Zero)
                return false;
            try
            {
                return Marshal.ReadInt32(pointer) >= 40 &&
                    SupportedImageSize(Marshal.ReadInt32(pointer, 4), Math.Abs((long)Marshal.ReadInt32(pointer, 8)));
            }
            finally { GlobalUnlock(handle); }
        }
        finally { CloseClipboard(); }
    }

    public static IDataObject? ReadClipboard(uint sequence)
    {
        if (sequence == 0 || !CanUseLocalClipboard || ClipboardSequence != sequence || ClipboardOwnerIsPasswordManager() || !ClipboardFlagsAllowRead())
            return null;

        var data = Clipboard.GetDataObject();
        if (data is null || ClipboardSequence != sequence)
            return null;
        foreach (var format in data.GetFormats(autoConvert: false))
        {
            if (format.Equals(ClipboardPrivacy, StringComparison.OrdinalIgnoreCase) ||
                format.Contains("Clipboard Viewer Ignore", StringComparison.OrdinalIgnoreCase) ||
                format.Contains("password", StringComparison.OrdinalIgnoreCase) ||
                format.Contains("keepass", StringComparison.OrdinalIgnoreCase) ||
                format.Equals("org.nspasteboard.ConcealedType", StringComparison.OrdinalIgnoreCase))
                return null;
        }
        return ClipboardSequence == sequence ? data : null;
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
        if (!SupportedImageSize(area.Width, area.Height))
            throw new IOException("Unsupported screenshot dimensions.");
        using var image = new Bitmap(area.Width, area.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var graphics = Graphics.FromImage(image))
            graphics.CopyFromScreen(area.Location, System.Drawing.Point.Empty, area.Size, CopyPixelOperation.SourceCopy);

        var bits = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
            System.Drawing.Imaging.ImageLockMode.ReadOnly, image.PixelFormat);
        try
        {
            var result = BitmapSource.Create(image.Width, image.Height, 96, 96, PixelFormats.Bgr24, null,
                bits.Scan0, checked(bits.Stride * image.Height), bits.Stride);
            result.Freeze();
            return result;
        }
        finally { image.UnlockBits(bits); }
    }

    internal static bool SupportedImageSize(long width, long height) =>
        width is > 0 and <= 16384 && height is > 0 and <= 16384 && width * height <= 40_000_000;

    public static BitmapSource DecodeImage(Stream stream)
    {
        // The watcher only accepts PNGs. Check IHDR before WIC allocates decoded pixels.
        Span<byte> header = stackalloc byte[24];
        stream.ReadExactly(header);
        if (!header[..8].SequenceEqual(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }) ||
            !header[12..16].SequenceEqual("IHDR"u8) ||
            !SupportedImageSize(BinaryPrimitives.ReadUInt32BigEndian(header[16..]), BinaryPrimitives.ReadUInt32BigEndian(header[20..])) ||
            stream.Length > 160_000_000)
            throw new InvalidDataException("Unsupported screenshot size or format.");
        stream.Position = 0;
        var result = BitmapFrame.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        result.Freeze();
        return result;
    }

    public static string PixelHash(BitmapSource bitmap)
    {
        if (!SupportedImageSize(bitmap.PixelWidth, bitmap.PixelHeight))
            throw new InvalidDataException("Unsupported screenshot dimensions.");
        var compatible = bitmap.Format == PixelFormats.Bgr24 ? bitmap :
            new FormatConvertedBitmap(bitmap, PixelFormats.Bgr24, null, 0);
        var stride = compatible.PixelWidth * 3;
        var rowsPerRead = Math.Max(1, 65_536 / stride);
        var pixels = new byte[rowsPerRead * stride];
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        for (var row = 0; row < compatible.PixelHeight; row += rowsPerRead)
        {
            var rows = Math.Min(rowsPerRead, compatible.PixelHeight - row);
            compatible.CopyPixels(new Int32Rect(0, row, compatible.PixelWidth, rows), pixels, stride, 0);
            hash.AppendData(pixels, 0, rows * stride);
        }
        return $"{compatible.PixelWidth}x{compatible.PixelHeight}:{Convert.ToHexString(hash.GetHashAndReset())}";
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
#pragma warning disable WPF0001 // WPF exposes the Windows 11 Fluent theme selector as experimental.
        Application.Current.ThemeMode = preference switch
        {
            "light" => System.Windows.ThemeMode.Light, "dark" => System.Windows.ThemeMode.Dark, _ => System.Windows.ThemeMode.System
        };
#pragma warning restore WPF0001
        var colors = light
            ? new[] { "#F3F3F3", "#FDFDFD", "#D4D4D4", "#1A1A1A", "#535353", "#005FB8", "#FFFFFF", "#E8EEF5", "#AA2742" }
            : new[] { "#202020", "#2B2B2B", "#464646", "#F5F5F5", "#C5C5C5", "#76B9ED", "#101820", "#363B40", "#FF94A7" };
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

    [DllImport("wtsapi32.dll", CharSet = CharSet.Unicode)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int info, out IntPtr buffer, out uint size);
    [DllImport("wtsapi32.dll")] private static extern void WTSFreeMemory(IntPtr buffer);
    [DllImport("user32.dll")] private static extern uint GetClipboardSequenceNumber();
    [DllImport("user32.dll")] private static extern bool OpenClipboard(IntPtr window);
    [DllImport("user32.dll")] private static extern bool CloseClipboard();
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterClipboardFormat(string name);
    [DllImport("user32.dll")] private static extern bool IsClipboardFormatAvailable(uint format);
    [DllImport("user32.dll")] private static extern IntPtr GetClipboardData(uint format);
    [DllImport("kernel32.dll")] private static extern nuint GlobalSize(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern IntPtr GlobalLock(IntPtr handle);
    [DllImport("kernel32.dll")] private static extern bool GlobalUnlock(IntPtr handle);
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

    public void Update(string record, string screenshot, string history,
        (string Record, string Screenshot, string History)? saved = null)
    {
        string[] choices = [record, screenshot, history];
        if (choices.SequenceEqual(current))
            return;

        var requested = choices.Select(Parse).ToArray();
        var configured = requested.OfType<(uint Modifiers, uint Key)>().ToArray();
        if (configured.Distinct().Count() != configured.Length)
            throw new FormatException(Core.T.Get("IdenticalHotkeys"));

        string[]? savedChoices = saved is { } settings ? [settings.Record, settings.Screenshot, settings.History] : null;
        var previous = current;
        Dispose();
        try
        {
            for (var index = 0; index < choices.Length; index++)
            {
                if (TryRegister(index + Record, requested[index]))
                    current[index] = choices[index];
                // An occupied, unchanged shortcut must not prevent saving other settings.
                else if (choices[index] != savedChoices?[index])
                    throw new Win32Exception(Core.T.Get("HotkeyUnavailable"));
            }
        }
        catch
        {
            Dispose();
            RegisterAvailable(previous[0], previous[1], previous[2]);
            throw;
        }
    }

    public IReadOnlyList<string> RegisterAvailable(string record, string screenshot, string history)
    {
        string[] choices = [record, screenshot, history];
        if (choices.SequenceEqual(current))
            return [];

        Dispose();
        var unavailable = new List<string>();
        var registered = new HashSet<(uint Modifiers, uint Key)>();
        for (var index = 0; index < choices.Length; index++)
        {
            try
            {
                var shortcut = Parse(choices[index]);
                if (shortcut is { } combination && !registered.Add(combination))
                {
                    unavailable.Add(choices[index]);
                    continue;
                }
                if (TryRegister(index + Record, shortcut))
                    current[index] = choices[index];
                else
                    unavailable.Add(choices[index]);
            }
            catch (FormatException)
            {
                unavailable.Add(choices[index]);
            }
        }
        return unavailable;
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

    private bool TryRegister(int id, (uint Modifiers, uint Key)? combination) =>
        combination is not { } hotkey || RegisterHotKey(window, id, hotkey.Modifiers, hotkey.Key);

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
