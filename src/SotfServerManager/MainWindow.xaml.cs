using System.ComponentModel;
using System.Windows;
using SotfServerManager.ViewModels;
using Forms = System.Windows.Forms;

namespace SotfServerManager;

public partial class MainWindow : Window
{
    readonly MainViewModel _vm = new();
    readonly Forms.NotifyIcon _tray;
    bool _exitRequested;   // set by the tray menu "Exit": the next close really closes
    bool _exitApproved;    // server stopped / user confirmed: let the close through
    bool _trayHintShown;

    public MainWindow()
    {
        InitializeComponent();
        DataContext = _vm;
        FitToScreen();
        _tray = CreateTrayIcon();
        Loaded += async (_, _) => await _vm.InitializeAsync();
        Closing += OnClosing;
        Closed += (_, _) => _tray.Dispose();
    }

    /// <summary>Keeps the window inside the work area on small screens (e.g. 1366x768).</summary>
    void FitToScreen()
    {
        var area = SystemParameters.WorkArea;
        Width = Math.Min(Width, area.Width * 0.95);
        Height = Math.Min(Height, area.Height * 0.95);
        MinWidth = Math.Min(MinWidth, area.Width);
        MinHeight = Math.Min(MinHeight, area.Height);
    }

    Forms.NotifyIcon CreateTrayIcon()
    {
        var menu = new Forms.ContextMenuStrip();
        var open = menu.Items.Add("Open SOTF Server Manager", null, (_, _) => ShowFromTray());
        open.Font = new System.Drawing.Font(open.Font, System.Drawing.FontStyle.Bold);
        menu.Items.Add(new Forms.ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitFromTray());

        var tray = new Forms.NotifyIcon
        {
            Text = "SOTF Server Manager",
            ContextMenuStrip = menu,
            Visible = true,
        };
        try
        {
            if (Environment.ProcessPath is { } path)
                tray.Icon = System.Drawing.Icon.ExtractAssociatedIcon(path);
        }
        catch { }
        tray.Icon ??= System.Drawing.SystemIcons.Application;
        tray.MouseClick += (_, e) => { if (e.Button == Forms.MouseButtons.Left) ShowFromTray(); };
        return tray;
    }

    void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    void ExitFromTray()
    {
        // Show the window first so any "stop the server?" confirmation has a visible owner.
        ShowFromTray();
        _exitRequested = true;
        Close();
    }

    async void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_exitApproved) return;

        // The window's close button (X) only hides the window; the app keeps running in the tray.
        if (!_exitRequested && !App.IsSessionEnding)
        {
            e.Cancel = true;
            Hide();
            if (!_trayHintShown)
            {
                _trayHintShown = true;
                _tray.ShowBalloonTip(3000, "SOTF Server Manager",
                    "Still running in the system tray. Right-click the icon and choose Exit to close it.", Forms.ToolTipIcon.Info);
            }
            return;
        }
        _exitRequested = false;

        if (!_vm.IsServerActive && !_vm.IsBusy) { _exitApproved = true; return; }
        e.Cancel = true;
        try
        {
            if (!await _vm.PrepareExitAsync()) return;
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "SOTF Server Manager");
        }
        _exitApproved = true;
        // Close() may not be called from inside the Closing event, so queue it.
        await Dispatcher.InvokeAsync(Close, System.Windows.Threading.DispatcherPriority.Background);
    }
}
