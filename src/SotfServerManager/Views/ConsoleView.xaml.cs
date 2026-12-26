using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using SotfServerManager.Services;
using SotfServerManager.ViewModels;

namespace SotfServerManager.Views;

public partial class ConsoleView : UserControl
{
    ConsoleViewModel? _vm;

    public ConsoleView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) =>
        {
            if (_vm != null) _vm.Log.Flushed -= ScrollToEnd;
            _vm = DataContext as ConsoleViewModel;
            if (_vm != null) _vm.Log.Flushed += ScrollToEnd;
        };
    }

    void ScrollToEnd()
    {
        if (_vm is not { AutoScroll: true } || LogList.Items.Count == 0) return;
        LogList.ScrollIntoView(LogList.Items[^1]);
    }

    void CopySelected(object sender, ExecutedRoutedEventArgs e)
    {
        var lines = LogList.SelectedItems.Cast<LogEntry>().OrderBy(x => x.Time).Select(x => x.Display);
        var text = string.Join(Environment.NewLine, lines);
        if (text.Length > 0) Clipboard.SetText(text);
    }
}
