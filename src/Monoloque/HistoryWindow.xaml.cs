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
        Entries.ItemsSource = items.Select(item => new HistoryItem(
            $"{item.CreatedAt.ToLocalTime():g}  ·  {item.Engine}", item.Text,
            Core.Language.IsRightToLeft(item.Text) ? FlowDirection.RightToLeft : FlowDirection.LeftToRight)).ToArray();
        Description.Text = items.Count == 0 ? T.Get("HistoryEmpty") : T.Format("HistoryCount", items.Count);
        Entries.SelectedIndex = items.Count > 0 ? 0 : -1;
        ClearButton.IsEnabled = items.Count > 0;
        CopyButton.IsEnabled = items.Count > 0;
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

    private sealed record HistoryItem(string Caption, string Text, FlowDirection Direction);
}
