using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Microsoft.Win32;
using SotfServerManager.Infrastructure;
using SotfServerManager.Services;

namespace SotfServerManager.ViewModels;

public sealed class CrashesViewModel : ObservableObject
{
    readonly MainViewModel _host;
    CrashReportInfo? _selected;
    string _details = "";
    string _summary = "";

    public CrashesViewModel(MainViewModel host)
    {
        _host = host;
        RefreshCommand = new RelayCommand(Refresh);
        ExportSelectedCommand = new AsyncRelayCommand(() => ExportAsync(Selected is { } s ? [s] : []), () => Selected != null);
        ExportAllCommand = new AsyncRelayCommand(() => ExportAsync(Items.ToList()));
        DeleteCommand = new RelayCommand(Delete, () => Selected != null);
        OpenFolderCommand = new RelayCommand(() => FileOps.OpenInExplorer(Selected?.Directory ?? AppPaths.CrashDirectory));

        var ui = Dispatcher.CurrentDispatcher;
        host.CrashReports.Changed += () => ui.BeginInvoke(Refresh, DispatcherPriority.Background);
        Refresh();
    }

    public ObservableCollection<CrashReportInfo> Items { get; } = new();
    public string CrashDirectory => AppPaths.CrashDirectory;
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public string Details { get => _details; private set => Set(ref _details, value); }
    public string TabHeader => Items.Count > 0 ? $"Crashes ({Items.Count})" : "Crashes";

    public CrashReportInfo? Selected
    {
        get => _selected;
        set
        {
            if (!Set(ref _selected, value)) return;
            Details = value == null ? "" : ReadReport(value);
        }
    }

    public ICommand RefreshCommand { get; }
    public ICommand ExportSelectedCommand { get; }
    public ICommand ExportAllCommand { get; }
    public ICommand DeleteCommand { get; }
    public ICommand OpenFolderCommand { get; }

    public void Refresh()
    {
        var keep = Selected?.Directory;
        Items.Clear();
        try
        {
            foreach (var r in _host.CrashReports.List()) Items.Add(r);
        }
        catch (Exception ex)
        {
            _host.Log.Error("Manager", $"Could not list crash reports: {ex.Message}");
        }
        Selected = Items.FirstOrDefault(r => r.Directory == keep) ?? Items.FirstOrDefault();
        Summary = Items.Count == 0
            ? "No crash reports. Server crashes, unexpected Steam assertions and errors in this app are recorded here automatically."
            : $"{Items.Count} crash report(s). The newest 50 are kept.";
        OnPropertyChanged(nameof(TabHeader));
    }

    static string ReadReport(CrashReportInfo r)
    {
        try { return File.ReadAllText(r.ReportFile); }
        catch (Exception ex) { return $"Could not read {r.ReportFile}: {ex.Message}"; }
    }

    async Task ExportAsync(IReadOnlyList<CrashReportInfo> reports)
    {
        var dialog = new SaveFileDialog
        {
            Title = "Save crash report for Claude Code",
            FileName = $"sotf-crash-report_{DateTime.Now:yyyyMMdd_HHmmss}.zip",
            Filter = "Zip file (*.zip)|*.zip",
            InitialDirectory = Directory.Exists(AppPaths.DownloadsDirectory) ? AppPaths.DownloadsDirectory : "",
        };
        if (dialog.ShowDialog() != true) return;

        await _host.CrashReports.ExportAsync(reports, dialog.FileName, _host.S);
        _host.Log.Success("Manager", $"Crash report exported: {dialog.FileName}");
        try { Clipboard.SetText(dialog.FileName); } catch { }
        if (Dialogs.Confirm(
                $"Saved {Path.GetFileName(dialog.FileName)} ({reports.Count} crash report(s) + logs + server config without password).\n\n" +
                "The path is copied to the clipboard: paste it into Claude Code and ask it to read the zip's README.md.\n" +
                "Steam IDs, the Discord webhook and the server password are removed.\n\nShow the file in Explorer?"))
            FileOps.OpenInExplorer(dialog.FileName);
    }

    void Delete()
    {
        var r = Selected;
        if (r == null) return;
        if (!Dialogs.Confirm($"Move the crash report '{r.FolderName}' to the Recycle Bin?")) return;
        _host.CrashReports.Delete(r);
        Refresh();
    }
}
