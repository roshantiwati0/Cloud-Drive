using System.Runtime.InteropServices;

namespace CloudSSD.Agent;

/// <summary>
/// Lightweight Win32 notification-area (system tray) icon + context menu using shell32/user32 directly,
/// so Cloud-SSD-Storage.exe stays under ~200 KB with zero WinForms runtime overhead.
/// </summary>
internal sealed class Win32TrayHost : IDisposable
{
    private const int WmDestroy = 0x0002;
    private const int WmCommand = 0x0111;
    private const int WmPowerBroadcast = 0x0218;
    private const int PbtApmResumeSuspend = 0x0007;
    private const int PbtApmResumeAutomatic = 0x0012;
    private const int WmLButtonDblClk = 0x0203;
    private const int WmRButtonUp = 0x0205;
    private const int WmContextMenu = 0x007B;
    private const int WmApp = 0x8000;
    private const int WmTrayCallback = WmApp + 1;
    private const int WmTraySync = WmApp + 2;
    private const int WmYieldExit = WmApp + 3;

    private const uint NimAdd = 0x00000000;
    private const uint NimModify = 0x00000001;
    private const uint NimDelete = 0x00000002;
    private const uint NifMessage = 0x00000001;
    private const uint NifIcon = 0x00000002;
    private const uint NifTip = 0x00000004;

    private const uint MfString = 0x00000000;
    private const uint MfSeparator = 0x00000800;
    private const uint MfGrayed = 0x00000001;
    private const uint TpmRightButton = 0x0002;
    private const uint TpmReturnCmd = 0x0100;

    private const int CmdOpenUi = 1001;
    private const int CmdHideTray = 1002;
    private const int CmdStopStorage = 1003;

    private readonly WndProcDelegate _wndProc;
    private readonly IntPtr _hwnd;
    private readonly IntPtr _hIcon;
    private readonly uint _taskbarCreatedMsg;
    private readonly Func<string> _getStatusText;
    private readonly Action _onOpenUi;
    private readonly Action _onHideTray;
    private readonly Action _onStopAll;
    private readonly Action _onTraySync;
    private readonly Action _onYieldExit;
    private readonly Action _onPowerResume;
    private bool _visible;
    private bool _iconAdded;
    private string _tooltip = "Cloud-SSD Storage (Running in background)";

    public Win32TrayHost(
        bool initialVisible,
        Func<string> getStatusText,
        Action onOpenUi,
        Action onHideTray,
        Action onStopAll,
        Action onTraySync,
        Action onYieldExit,
        Action onPowerResume)
    {
        _visible = initialVisible;
        _getStatusText = getStatusText;
        _onOpenUi = onOpenUi;
        _onHideTray = onHideTray;
        _onStopAll = onStopAll;
        _onTraySync = onTraySync;
        _onYieldExit = onYieldExit;
        _onPowerResume = onPowerResume;
        _wndProc = WndProc;
        _taskbarCreatedMsg = RegisterWindowMessageW("TaskbarCreated");

        var hInstance = GetModuleHandleW(null);
        ushort iconIdx = 0;
        var exePath = Environment.ProcessPath ?? "";
        _hIcon = File.Exists(exePath) ? ExtractAssociatedIconW(hInstance, exePath, ref iconIdx) : IntPtr.Zero;

        var clsName = "CloudSSD.StorageEngine.TrayWnd." + Guid.NewGuid().ToString("N")[..8];
        var wc = new WndClassEx
        {
            cbSize = (uint)Marshal.SizeOf<WndClassEx>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = clsName,
        };
        RegisterClassExW(ref wc);
        _hwnd = CreateWindowExW(0, clsName, "Cloud-SSD Storage Engine", 0, 0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

        if (_visible) ShowTrayIcon();
    }

    public void RunMessageLoop()
    {
        while (GetMessageW(out var msg, IntPtr.Zero, 0, 0) > 0)
        {
            TranslateMessage(ref msg);
            DispatchMessageW(ref msg);
        }
    }

    public void PostTraySync() => PostMessageW(_hwnd, WmTraySync, IntPtr.Zero, IntPtr.Zero);
    public void PostYieldExit() => PostMessageW(_hwnd, WmYieldExit, IntPtr.Zero, IntPtr.Zero);
    public void PostQuit() => PostMessageW(_hwnd, WmDestroy, IntPtr.Zero, IntPtr.Zero);

    public void SetVisible(bool visible)
    {
        _visible = visible;
        if (visible) ShowTrayIcon();
        else RemoveTrayIcon();
    }

    public void UpdateTooltip(string tip)
    {
        _tooltip = tip.Length > 120 ? tip[..120] : tip;
        if (!_iconAdded) return;
        var nid = CreateNid();
        nid.uFlags = NifTip;
        Shell_NotifyIconW(NimModify, ref nid);
    }

    private void ShowTrayIcon()
    {
        if (_hwnd == IntPtr.Zero) return;
        var nid = CreateNid();
        nid.uFlags = NifMessage | NifIcon | NifTip;
        var op = _iconAdded ? NimModify : NimAdd;
        if (Shell_NotifyIconW(op, ref nid))
            _iconAdded = true;
    }

    private void RemoveTrayIcon()
    {
        if (!_iconAdded || _hwnd == IntPtr.Zero) return;
        var nid = CreateNid();
        Shell_NotifyIconW(NimDelete, ref nid);
        _iconAdded = false;
    }

    private NotifyIconData CreateNid() => new()
    {
        cbSize = (uint)Marshal.SizeOf<NotifyIconData>(),
        hWnd = _hwnd,
        uID = 1,
        uCallbackMessage = WmTrayCallback,
        hIcon = _hIcon,
        szTip = _tooltip,
    };

    private IntPtr WndProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreatedMsg && _taskbarCreatedMsg != 0)
        {
            _iconAdded = false;
            if (_visible) ShowTrayIcon();
            return IntPtr.Zero;
        }

        switch ((int)msg)
        {
            case WmTrayCallback:
                var ev = (int)((long)lParam & 0xFFFF);
                if (ev == WmLButtonDblClk)
                    _onOpenUi();
                else if (ev is WmRButtonUp or WmContextMenu)
                    ShowContextMenu(hwnd);
                return IntPtr.Zero;

            case WmTraySync:
                _onTraySync();
                return IntPtr.Zero;

            case WmYieldExit:
                _onYieldExit();
                return IntPtr.Zero;

            case WmCommand:
                var cmd = (int)((long)wParam & 0xFFFF);
                if (cmd == CmdOpenUi) _onOpenUi();
                else if (cmd == CmdHideTray) _onHideTray();
                else if (cmd == CmdStopStorage) _onStopAll();
                return IntPtr.Zero;

            case WmPowerBroadcast:
                var pbt = (int)wParam;
                if (pbt is PbtApmResumeSuspend or PbtApmResumeAutomatic)
                    _onPowerResume();
                return (IntPtr)1;

            case WmDestroy:
                RemoveTrayIcon();
                PostQuitMessage(0);
                return IntPtr.Zero;
        }
        return DefWindowProcW(hwnd, msg, wParam, lParam);
    }

    private void ShowContextMenu(IntPtr hwnd)
    {
        var menu = CreatePopupMenu();
        if (menu == IntPtr.Zero) return;
        try
        {
            AppendMenuW(menu, MfString | MfGrayed, 0, "Cloud-SSD Background Engine");
            AppendMenuW(menu, MfString | MfGrayed, 0, _getStatusText());
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, CmdOpenUi, "Open Cloud-SSD");
            AppendMenuW(menu, MfString, CmdHideTray, "Hide Tray Icon (keep storage running)");
            AppendMenuW(menu, MfSeparator, 0, null);
            AppendMenuW(menu, MfString, CmdStopStorage, "Stop Storage & Drives");

            GetCursorPos(out var pt);
            SetForegroundWindow(hwnd);
            var selected = TrackPopupMenuEx(menu, TpmRightButton | TpmReturnCmd, pt.X, pt.Y, hwnd, IntPtr.Zero);
            if (selected != 0)
                PostMessageW(hwnd, WmCommand, (IntPtr)selected, IntPtr.Zero);
        }
        finally
        {
            DestroyMenu(menu);
        }
    }

    public void Dispose()
    {
        RemoveTrayIcon();
        if (_hwnd != IntPtr.Zero) DestroyWindow(_hwnd);
        if (_hIcon != IntPtr.Zero) DestroyIcon(_hIcon);
    }

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct PointStruct { public int X; public int Y; }

    [StructLayout(LayoutKind.Sequential)]
    private struct MsgStruct
    {
        public IntPtr hwnd;
        public uint message;
        public IntPtr wParam;
        public IntPtr lParam;
        public uint time;
        public PointStruct pt;
        public uint lPrivate;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WndClassEx
    {
        public uint cbSize;
        public uint style;
        public IntPtr lpfnWndProc;
        public int cbClsExtra;
        public int cbWndExtra;
        public IntPtr hInstance;
        public IntPtr hIcon;
        public IntPtr hCursor;
        public IntPtr hbrBackground;
        public string? lpszMenuName;
        public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NotifyIconData
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)]
        public string szTip;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string? lpModuleName);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern uint RegisterWindowMessageW(string lpString);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern ushort RegisterClassExW(ref WndClassEx lpwcx);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr CreateWindowExW(uint exStyle, string className, string windowName, uint style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr instance, IntPtr param);
    [DllImport("user32.dll")] private static extern bool DestroyWindow(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern int GetMessageW(out MsgStruct lpMsg, IntPtr hWnd, uint min, uint max);
    [DllImport("user32.dll")] private static extern bool TranslateMessage(ref MsgStruct lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DispatchMessageW(ref MsgStruct lpMsg);
    [DllImport("user32.dll")] private static extern IntPtr DefWindowProcW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] private static extern void PostQuitMessage(int nExitCode);
    [DllImport("user32.dll")] private static extern IntPtr CreatePopupMenu();
    [DllImport("user32.dll")] private static extern bool DestroyMenu(IntPtr hMenu);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool AppendMenuW(IntPtr hMenu, uint uFlags, int uIDNewItem, string? lpNewItem);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out PointStruct lpPoint);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] private static extern int TrackPopupMenuEx(IntPtr hMenu, uint flags, int x, int y, IntPtr hwnd, IntPtr tpmParams);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr hIcon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr ExtractAssociatedIconW(IntPtr hInst, string lpIconPath, ref ushort lpiIcon);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern bool Shell_NotifyIconW(uint dwMessage, ref NotifyIconData lpData);
}
