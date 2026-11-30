using System.Runtime.InteropServices;
using System.Windows.Automation;
using System.Windows.Automation.Text;

namespace Monoloque.Windows;

// Use printable Unicode packets for edits that support a caret but cannot safely replace text.
internal sealed class KeyboardDestination(IntPtr window, string key, string before, string after) : DictationDestination(key)
{
    private const int ContextLength = 32;
    private static readonly int[] HeldKeys = [0x01, 0x02, 0x10, 0x11, 0x12, 0x5b, 0x5c];
    internal override bool SupportsRevisions => false;
    private string Before => before;
    private string After => after;

    internal static KeyboardDestination? TryBind(IntPtr window, AutomationElement element)
    {
        var properties = element.Current;
        if (!properties.IsEnabled || !properties.HasKeyboardFocus || properties.IsPassword ||
            properties.ControlType != ControlType.Edit && properties.ControlType != ControlType.Document ||
            !element.TryGetCurrentPattern(TextPattern.Pattern, out var pattern))
            return null;

        var selections = ((TextPattern)pattern).GetSelection();
        if (selections.Length != 1)
            return null;
        var caret = selections[0];
        if (caret.CompareEndpoints(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End) != 0)
            return null;
        if (element.TryGetCurrentPattern(ValuePattern.Pattern, out var value))
        {
            if (((ValuePattern)value).Current.IsReadOnly)
                return null;
        }
        else if (caret.GetAttributeValue(TextPattern.IsReadOnlyAttribute) is not false)
            return null;

        var left = caret.Clone();
        var right = caret.Clone();
        left.MoveEndpointByUnit(TextPatternRangeEndpoint.Start, TextUnit.Character, -ContextLength);
        right.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character, ContextLength);
        var id = string.Join(".", element.GetRuntimeId());
        return new(window, $"keys:{window}:{properties.ProcessId}:{id}", Tail(left.GetText(256)), Head(right.GetText(256)));
    }

    public override bool Matches(DictationDestination? observed, string inserted) =>
        observed is KeyboardDestination target && Key == target.Key && target.After == After &&
        target.Before == Tail(Before + PrintableText(inserted));

    public override bool Replace(string previous, string next)
    {
        if (!next.StartsWith(previous, StringComparison.Ordinal) || GetForegroundWindow() != window ||
            !Desktop.CanUseLocalClipboard || HeldKeys.Any(key => GetAsyncKeyState(key) < 0))
            return false;
        var focused = AutomationElement.FocusedElement;
        if (focused is null || !Matches(TryBind(window, focused), previous))
            return false;

        var existing = PrintableText(previous);
        var expected = PrintableText(next);
        if (!expected.StartsWith(existing, StringComparison.Ordinal))
            return false;
        var suffix = expected.AsSpan(existing.Length);
        if (suffix.IsEmpty)
            return true;
        if (suffix.Length > 4096)
            return false;

        var events = new Input[suffix.Length * 2];
        for (int index = 0; index < suffix.Length; index++)
        {
            events[2 * index] = Packet(suffix[index], 0x0004);
            events[2 * index + 1] = Packet(suffix[index], 0x0004 | 0x0002);
        }
        // Recheck after building the packets. SendInput is routed to the foreground.
        if (GetForegroundWindow() != window || !focused.Current.HasKeyboardFocus ||
            HeldKeys.Any(key => GetAsyncKeyState(key) < 0))
            return false;
        return SendInput((uint)events.Length, events, Marshal.SizeOf<Input>()) == events.Length;
    }

    internal static string PrintableText(string text)
    {
        var normalized = text.Replace("\r\n", "\n", StringComparison.Ordinal);
        return string.Concat(normalized.Select(ch => ch is '\n' or '\r' or '\t' ? ' ' : ch)
            .Where(ch => !char.IsControl(ch)));
    }

    private static string Tail(string text) => text.Length <= ContextLength ? text : text[^ContextLength..];
    private static string Head(string text) => text.Length <= ContextLength ? text : text[..ContextLength];

    private static Input Packet(char character, uint flags) => new()
    {
        Type = 1,
        Data = new() { Keyboard = new() { Scan = character, Flags = flags } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public KeyboardInput Keyboard;
        // INPUT has the size and alignment of its largest native union member.
        [FieldOffset(0)] public MouseInput Mouse;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, Scan;
        public uint Flags, Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint MouseData, Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] Input[] events, int size);
}
