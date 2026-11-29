using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using Monoloque.Windows;
using Monoloque.Core;

namespace Monoloque;

public partial class HistoryWindow : Window
{
    private readonly Func<int, Task<bool>> copy;
    private readonly Action clear;

    internal HistoryWindow(IReadOnlyList<Dictation> entries, Func<int, Task<bool>> copy, Action clear)
    {
        this.copy = copy;
        this.clear = clear;
        InitializeComponent();
        SetEntries(entries);
        SourceInitialized += (_, _) => Desktop.ProtectFromCapture(new WindowInteropHelper(this).Handle);
        Loaded += (_, _) => Entries.Focus();
    }

    internal void SetEntries(IReadOnlyList<Dictation> items)
    {
        var selected = (Entries.SelectedItem as HistoryItem)?.Result;
        var firstEntry = Entries.Items.Count == 0 && items.Count > 0;
        var rows = items.Select(item => new HistoryItem(item)).ToArray();
        var selection = Array.FindIndex(rows, row => ReferenceEquals(row.Result, selected));
        Entries.ItemsSource = rows;
        Description.Text = items.Count == 0 ? T.Get("HistoryEmpty") : T.Format("HistoryCount", items.Count);
        Entries.SelectedIndex = firstEntry ? 0 : selection;
        ClearButton.IsEnabled = items.Count > 0;
        CopyButton.IsEnabled = Entries.SelectedIndex >= 0;
    }

    private void KeepKeyboardActions(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            e.Handled = true;
            Close();
        }
    }

    private void ClearClick(object sender, RoutedEventArgs e) => clear();
    private void SelectEntry(object sender, SelectionChangedEventArgs e) =>
        CopyButton.IsEnabled = Entries.SelectedIndex >= 0;

    private async void CopyClick(object sender, RoutedEventArgs e) => await CopySelected();
    private async void DoubleClickEntry(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(Entries, (DependencyObject)e.OriginalSource) is ListBoxItem)
            await CopySelected();
    }

    private async Task CopySelected()
    {
        if (Entries.SelectedIndex < 0)
            return;
        if (await copy(Entries.SelectedIndex))
            Close();
        else
            Status.Text = Desktop.ClipboardError;
    }

    private sealed record HistoryItem(Dictation Result)
    {
        public string Caption => $"{Result.CreatedAt.ToLocalTime():g}  ·  {Result.Engine}";
        public string Text => Result.Text;
        public FlowDirection Direction => Core.Language.IsRightToLeft(Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
    }
}
