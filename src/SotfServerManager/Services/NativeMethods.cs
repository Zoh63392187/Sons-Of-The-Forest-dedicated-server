using System.Runtime.InteropServices;

namespace SotfServerManager.Services;

internal static class NativeMethods
{
    const uint CTRL_C_EVENT = 0;

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool AttachConsole(uint dwProcessId);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool FreeConsole();

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool SetConsoleCtrlHandler(IntPtr handlerRoutine, bool add);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool GenerateConsoleCtrlEvent(uint dwCtrlEvent, uint dwProcessGroupId);

    /// <summary>
    /// Sends Ctrl+C to a console process (the same as pressing Ctrl+C in its window) so it can shut down cleanly.
    /// Our own process ignores the event while attached. Call <see cref="RestoreCtrlHandler"/> afterwards.
    /// </summary>
    public static bool SendCtrlC(int processId)
    {
        FreeConsole();
        if (!AttachConsole((uint)processId)) return false;
        try
        {
            SetConsoleCtrlHandler(IntPtr.Zero, true);
            return GenerateConsoleCtrlEvent(CTRL_C_EVENT, 0);
        }
        finally
        {
            FreeConsole();
        }
    }

    public static void RestoreCtrlHandler() => SetConsoleCtrlHandler(IntPtr.Zero, false);

    // ---- Finding and answering dialogs of other processes ----

    delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint processId);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr hWnd);
    [DllImport("user32.dll")] static extern int GetDlgCtrlID(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hWnd, System.Text.StringBuilder name, int max);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, System.Text.StringBuilder lParam,
        uint flags, uint timeoutMs, out IntPtr result);
    [DllImport("user32.dll")]
    static extern IntPtr SendMessageTimeout(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam,
        uint flags, uint timeoutMs, out IntPtr result);

    const uint WM_GETTEXT = 0x000D, WM_GETTEXTLENGTH = 0x000E, WM_COMMAND = 0x0111;
    const uint SMTO_ABORTIFHUNG = 0x0002;

    public sealed record DialogButton(IntPtr Handle, int ControlId, string Text);
    public sealed record DialogInfo(IntPtr Handle, int ProcessId, string Title, string Text, IReadOnlyList<DialogButton> Buttons);

    static string GetClass(IntPtr hWnd)
    {
        var sb = new System.Text.StringBuilder(256);
        GetClassName(hWnd, sb, sb.Capacity);
        return sb.ToString();
    }

    /// <summary>Window text via WM_GETTEXT with a timeout, so a hung process cannot block us.</summary>
    static string GetText(IntPtr hWnd)
    {
        if (SendMessageTimeout(hWnd, WM_GETTEXTLENGTH, IntPtr.Zero, IntPtr.Zero, SMTO_ABORTIFHUNG, 500, out var len) == IntPtr.Zero)
            return "";
        int n = (int)len;
        if (n <= 0) return "";
        var sb = new System.Text.StringBuilder(n + 1);
        SendMessageTimeout(hWnd, WM_GETTEXT, n + 1, sb, SMTO_ABORTIFHUNG, 500, out _);
        return sb.ToString();
    }

    /// <summary>Visible standard dialogs (class #32770, e.g. message boxes) with exactly this title, from any process.</summary>
    public static List<DialogInfo> FindDialogs(string title)
    {
        var handles = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            if (IsWindowVisible(h) && GetClass(h) == "#32770") handles.Add(h);
            return true;
        }, IntPtr.Zero);

        var result = new List<DialogInfo>();
        foreach (var h in handles)
        {
            if (!string.Equals(GetText(h), title, StringComparison.Ordinal)) continue;
            GetWindowThreadProcessId(h, out uint pid);
            var texts = new List<string>();
            var buttons = new List<DialogButton>();
            EnumChildWindows(h, (c, _) =>
            {
                var cls = GetClass(c);
                var text = GetText(c);
                if (cls == "Button") buttons.Add(new DialogButton(c, GetDlgCtrlID(c), text.Replace("&", "")));
                else if (cls == "Static" && text.Length > 0) texts.Add(text);
                return true;
            }, IntPtr.Zero);
            result.Add(new DialogInfo(h, (int)pid, title, string.Join(Environment.NewLine, texts), buttons));
        }
        return result;
    }

    /// <summary>Clicks a dialog button the way the dialog itself would see it (WM_COMMAND / BN_CLICKED).</summary>
    public static bool ClickDialogButton(IntPtr dialog, DialogButton button) =>
        PostMessage(dialog, WM_COMMAND, button.ControlId & 0xFFFF, button.Handle);

    // ---- Recycle Bin ----

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        public int fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHFileOperation(ref SHFILEOPSTRUCT lpFileOp);

    const uint FO_DELETE = 3;
    const ushort FOF_SILENT = 0x0004, FOF_NOCONFIRMATION = 0x0010, FOF_ALLOWUNDO = 0x0040, FOF_NOERRORUI = 0x0400;

    /// <summary>Moves a file or folder to the Recycle Bin (recoverable delete).</summary>
    public static void MoveToRecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT
        {
            wFunc = FO_DELETE,
            pFrom = Path.GetFullPath(path) + '\0', // must be double-null terminated
            fFlags = FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT | FOF_NOERRORUI,
        };
        int result = SHFileOperation(ref op);
        if (result != 0 || op.fAnyOperationsAborted != 0)
            throw new IOException($"Could not move '{path}' to the Recycle Bin (code {result}).");
    }
}
