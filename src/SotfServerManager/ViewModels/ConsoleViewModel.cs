using System.ComponentModel;
using System.Diagnostics;
using System.Windows.Data;
using System.Windows.Input;
using SotfServerManager.Infrastructure;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

public sealed class ConsoleViewModel : ObservableObject
{
    string _filterText = "";
    bool _onlyProblems;
    bool _autoScroll = true;

    public ConsoleViewModel(LogService log)
    {
        Log = log;
        View = CollectionViewSource.GetDefaultView(log.Entries);
        View.Filter = Matches;
        ClearCommand = new RelayCommand(log.Clear);
        OpenLogFolderCommand = new RelayCommand(() => FileOps.OpenInExplorer(AppPaths.LogDirectory));
        OpenServerLogCommand = new RelayCommand(OpenServerLog);
    }

    public ICommand OpenServerLogCommand { get; }

    /// <summary>Follows the newest server log live in a PowerShell window (Get-Content -Wait).</summary>
    static void OpenServerLog()
    {
        var path = ServerLogFile.Latest();
        if (path == null)
        {
            Dialogs.Info("There is no server log yet. A new one is created every time the server starts.");
            return;
        }
        var quoted = path.Replace("'", "''");
        var script = $"$Host.UI.RawUI.WindowTitle = 'Server log (live) - {System.IO.Path.GetFileName(path)}'; " +
                     $"Get-Content -LiteralPath '{quoted}' -Tail 500 -Wait -Encoding UTF8";
        Process.Start(new ProcessStartInfo("powershell.exe")
        {
            UseShellExecute = true,
            ArgumentList = { "-NoProfile", "-NoExit", "-Command", script },
        });
    }

    public LogService Log { get; }
    public ICollectionView View { get; }
    public ICommand ClearCommand { get; }
    public ICommand OpenLogFolderCommand { get; }

    public string FilterText
    {
        get => _filterText;
        set { if (Set(ref _filterText, value ?? "")) View.Refresh(); }
    }

    public bool OnlyProblems
    {
        get => _onlyProblems;
        set { if (Set(ref _onlyProblems, value)) View.Refresh(); }
    }

    public bool AutoScroll
    {
        get => _autoScroll;
        set => Set(ref _autoScroll, value);
    }

    bool Matches(object item)
    {
        var e = (LogEntry)item;
        if (_onlyProblems && e.Level is not (LogLevel.Warning or LogLevel.Error)) return false;
        return _filterText.Length == 0 ||
               e.Text.Contains(_filterText, StringComparison.OrdinalIgnoreCase) ||
               e.Source.Contains(_filterText, StringComparison.OrdinalIgnoreCase);
    }
}
