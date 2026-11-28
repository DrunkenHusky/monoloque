using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;
using System.Windows.Automation.Text;
using Microsoft.CSharp.RuntimeBinder;

namespace Monoloque.Windows;

// Bind each phrase when audio arrives. Never send keystrokes to whichever app has focus later.
internal abstract class DictationDestination(string key)
{
    public string Key { get; } = key;
    public abstract bool Matches(DictationDestination? observed, string inserted);
    public abstract bool Replace(string previous, string next);

    public static DictationDestination? Capture()
    {
        try
        {
            var hwnd = GetForegroundWindow();
            GetWindowThreadProcessId(hwnd, out var process);
            if (process == 0 || process == Environment.ProcessId) return null;
            if (ClassName(hwnd) == "XLMAIN") return ExcelCell.Capture(hwnd);
            var element = AutomationElement.FocusedElement;
            if (element is null || element.Current.ProcessId != process || element.Current.IsPassword ||
                !element.Current.HasKeyboardFocus || !element.Current.IsEnabled ||
                element.Current.ControlType != ControlType.Edit) return null;
            return PlainField.Capture(element);
        }
        catch (Exception e) when (Unavailable(e)) { return null; }
    }

    internal static DictationDestination? BindExcelCell(IntPtr window, object? candidate) =>
        candidate is null ? null : ExcelCell.Bind(window, candidate);

    internal static bool Unavailable(Exception e) => e is COMException or InvalidOperationException or
        ElementNotAvailableException or UnauthorizedAccessException or NotSupportedException or RuntimeBinderException or ArgumentException;

    private sealed class PlainField(string key, AutomationElement element, ValuePattern value, TextPattern text,
        string before, string after) : DictationDestination(key)
    {
        public static PlainField? Capture(AutomationElement field)
        {
            if (!field.TryGetCurrentPattern(ValuePattern.Pattern, out var vp) || ((ValuePattern)vp).Current.IsReadOnly ||
                !field.TryGetCurrentPattern(TextPattern.Pattern, out var tp)) return null;
            var pattern = (TextPattern)tp;
            var selections = pattern.GetSelection();
            if (selections.Length != 1 || selections[0].GetText(1).Length != 0) return null;
            var left = pattern.DocumentRange.Clone();
            left.MoveEndpointByRange(TextPatternRangeEndpoint.End, selections[0], TextPatternRangeEndpoint.Start);
            var prefix = left.GetText(32769);
            var val = ((ValuePattern)vp).Current.Value;
            if (val.Length > 32768 || !val.StartsWith(prefix, StringComparison.Ordinal)) return null;
            return new(string.Join(".", field.GetRuntimeId()), field, (ValuePattern)vp, pattern, prefix, val[prefix.Length..]);
        }

        private string Prefix => before;
        private string Suffix => after;

        public override bool Matches(DictationDestination? observed, string inserted) =>
            observed is PlainField field && Key == field.Key && field.Prefix == before + inserted && field.Suffix == after;

        public override bool Replace(string previous, string next)
        {
            if (!element.Current.HasKeyboardFocus || value.Current.IsReadOnly || element.Current.IsPassword ||
                value.Current.Value != before + previous + after) return false;
            var selection = text.GetSelection();
            if (selection.Length != 1 || selection[0].GetText(1).Length != 0) return false;
            var left = text.DocumentRange.Clone();
            left.MoveEndpointByRange(TextPatternRangeEndpoint.End, selection[0], TextPatternRangeEndpoint.Start);
            if (left.GetText(32769) != before + previous) return false;
            value.SetValue(before + next + after);
            var caret = text.DocumentRange.Clone();
            caret.MoveEndpointByRange(TextPatternRangeEndpoint.End, caret, TextPatternRangeEndpoint.Start);
            caret.MoveEndpointByUnit(TextPatternRangeEndpoint.End, TextUnit.Character,
                System.Globalization.StringInfo.ParseCombiningCharacters(before + next).Length);
            caret.MoveEndpointByRange(TextPatternRangeEndpoint.Start, caret, TextPatternRangeEndpoint.End);
            caret.Select();
            return true;
        }
    }

    private sealed class ExcelCell(string key, IntPtr window, dynamic cell, string initial) : DictationDestination(key)
    {
        public static ExcelCell? Capture(IntPtr window)
        {
            var sheetWindow = IntPtr.Zero;
            EnumChildWindows(window, (child, _) =>
            {
                if (ClassName(child) != "EXCEL7") return true;
                sheetWindow = child;
                return false;
            }, IntPtr.Zero);
            var dispatch = new Guid("00020400-0000-0000-C000-000000000046");
            if (sheetWindow == IntPtr.Zero ||
                AccessibleObjectFromWindow(sheetWindow, 0xfffffff0, ref dispatch, out var native) != 0) return null;
            dynamic view = native;
            return BindExcelCell(window, (object?)view.ActiveCell) as ExcelCell;
        }

        public static ExcelCell? Bind(IntPtr window, object candidate)
        {
            dynamic range = candidate;
            if ((bool)range.HasFormula || (bool)range.MergeCells) return null;
            object? content = range.Value2;
            if (content is not (null or string)) return null;
            return new(Address(window, range), window, range, (string?)content ?? "");
        }

        private string Initial => initial;
        private static string Address(IntPtr hwnd, dynamic range) =>
            $"{hwnd}:{range.Worksheet.Parent.FullName}:{range.Worksheet.CodeName}:{range.Address}";
        private static string ExcelText(string value) => value.Replace("\r\n", "\n", StringComparison.Ordinal);

        public override bool Matches(DictationDestination? observed, string inserted) =>
            observed is ExcelCell other && Key == other.Key && other.Initial == initial + ExcelText(inserted);

        public override bool Replace(string previous, string next)
        {
            object? value = cell.Value2;
            if (Address(window, cell) != Key || (bool)cell.HasFormula || (bool)cell.MergeCells ||
                value is not (null or string) || ((string?)value ?? "") != initial + ExcelText(previous))
                return false;
            // The apostrophe keeps dictated formulas, dates and numbers literal in Excel.
            cell.Value2 = "'" + initial + ExcelText(next);
            return true;
        }
    }

    private static string ClassName(IntPtr hwnd)
    {
        var name = new StringBuilder(128);
        GetClassName(hwnd, name, name.Capacity);
        return name.ToString();
    }

    private delegate bool EnumChild(IntPtr hwnd, IntPtr state);
    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint process);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr hwnd, StringBuilder name, int count);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumChild callback, IntPtr state);
    [DllImport("oleacc.dll")] private static extern int AccessibleObjectFromWindow(IntPtr hwnd, uint id, ref Guid iid,
        [MarshalAs(UnmanagedType.IDispatch)] out object result);
}
