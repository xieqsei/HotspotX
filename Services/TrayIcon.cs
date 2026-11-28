using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace XHotspot.Services;

/// <summary>
/// 纯 Win32 Shell_NotifyIcon 实现的托盘图标，不依赖额外 NuGet 包。
/// 菜单：打开面板 / 开/关热点 / 退出。
/// </summary>
internal sealed class TrayIcon : IDisposable
{
    private const int WM_APP = 0x8000;
    private const int WM_TRAY = WM_APP + 1;
    private const int WM_LBUTTONUP = 0x0202;
    private const int WM_LBUTTONDBLCLK = 0x0203;
    private const int WM_RBUTTONUP = 0x0205;
    private const int WM_CONTEXTMENU = 0x007B;
    private const int WM_NULL = 0x0000;

    private const uint NIF_MESSAGE = 0x01;
    private const uint NIF_ICON = 0x02;
    private const uint NIF_TIP = 0x04;
    private const uint NIF_STATE = 0x08;
    private const uint NIF_INFO = 0x10;
    private const uint NIF_SHOWTIP = 0x80;

    private const uint NIIF_USER = 0x04;
    private const uint NIIF_LARGE_ICON = 0x20;

    private const int SmCxSmIcon = 49;
    private const uint ImageIcon = 1;
    private const uint LrLoadFromFile = 0x10;

    private const uint NIM_ADD = 0x00;
    private const uint NIM_MODIFY = 0x01;
    private const uint NIM_DELETE = 0x02;
    private const uint NIM_SETVERSION = 0x04;

    private const uint NOTIFYICON_VERSION_4 = 4;

    private const uint MF_STRING = 0x0000;
    private const uint MF_SEPARATOR = 0x0800;
    private const uint TPM_RETURNCMD = 0x0100;
    private const uint TPM_RIGHTBUTTON = 0x0002;

    private const int ID_OPEN = 1;
    private const int ID_TOGGLE = 2;
    private const int ID_EXIT = 3;

    private readonly Action _onOpen;
    private readonly Action _onToggle;
    private readonly Action _onExit;
    private readonly Func<(bool isOn, int clients)> _stateProvider;

    private readonly WndProcDelegate _wndProc;
    private readonly uint _taskbarCreatedMessage;
    private IntPtr _hwnd;
    private IntPtr _icon;
    private bool _disposed;
    private string _lastTip = "";

    public TrayIcon(Action onOpen, Action onToggle, Action onExit, Func<(bool, int)> stateProvider)
    {
        _onOpen = onOpen;
        _onToggle = onToggle;
        _onExit = onExit;
        _stateProvider = stateProvider;
        _wndProc = WndProc;

        _taskbarCreatedMessage = RegisterWindowMessage("TaskbarCreated");

        var hInstance = GetModuleHandle(null);
        var className = "XHotspotTrayWindow_" + Guid.NewGuid().ToString("N");

        var wc = new WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf<WNDCLASSEX>(),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProc),
            hInstance = hInstance,
            lpszClassName = className
        };
        RegisterClassEx(ref wc);

        // 普通隐藏窗口（而非 message-only），保证 TrackPopupMenu 能正常弹出与消失
        _hwnd = CreateWindowEx(0, className, "XHotspotTray", 0x80000000 /* WS_POPUP */, 0, 0, 0, 0,
            IntPtr.Zero, IntPtr.Zero, hInstance, IntPtr.Zero);

        _icon = LoadAppIcon();

        var data = CreateIconData();
        Shell_NotifyIcon(NIM_ADD, ref data);
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_SETVERSION, ref data);
    }

    /// <summary>
    /// 优先从安装目录的 Assets\app.ico 按系统小图标尺寸加载（图标内含 16/20/24px 简化帧），
    /// 保证通知区域、通知气泡与任务栏/应用列表图标一致；失败时回退到 exe 自带图标。
    /// </summary>
    private static IntPtr LoadAppIcon()
    {
        try
        {
            var icoPath = System.IO.Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (System.IO.File.Exists(icoPath))
            {
                var size = GetSystemMetrics(SmCxSmIcon);
                if (size <= 0) size = 16;
                var icon = LoadImage(IntPtr.Zero, icoPath, ImageIcon, size, size, LrLoadFromFile);
                if (icon != IntPtr.Zero) return icon;
            }
        }
        catch
        {
            // 继续尝试从 exe 提取
        }

        try
        {
            var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName;
            if (!string.IsNullOrEmpty(exe) && ExtractIconEx(exe, 0, out _, out var small, 1) > 0 && small != IntPtr.Zero)
                return small;
        }
        catch
        {
            // 回退到系统默认图标
        }

        return LoadIcon(IntPtr.Zero, new IntPtr(32512) /* IDI_APPLICATION */);
    }

    private NOTIFYICONDATA CreateIconData()
    {
        var tip = BuildTip();
        _lastTip = tip;

        return new NOTIFYICONDATA
        {
            cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
            hWnd = _hwnd,
            uID = 1,
            uFlags = NIF_MESSAGE | NIF_ICON | NIF_TIP | NIF_SHOWTIP,
            uCallbackMessage = WM_TRAY,
            hIcon = _icon,
            szTip = tip
        };
    }

    private string BuildTip()
    {
        var (isOn, clients) = SafeState();
        return isOn ? I18n.T("tray.tipOn", clients) : I18n.T("tray.tipOff");
    }

    private (bool isOn, int clients) SafeState()
    {
        try { return _stateProvider(); }
        catch { return (false, 0); }
    }

    /// <summary>刷新托盘悬浮提示与菜单相关状态。</summary>
    public void Update()
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;

        var (isOn, clients) = SafeState();
        var tip = isOn ? I18n.T("tray.tipOn", clients) : I18n.T("tray.tipOff");
        if (tip == _lastTip) return;

        var data = CreateIconData();
        data.szTip = tip;
        data.uFlags = NIF_TIP | NIF_SHOWTIP;
        data.uVersion = NOTIFYICON_VERSION_4;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
        _lastTip = tip;
    }

    /// <summary>在系统通知区域弹出一条气泡/通知（静默启动时使用）。</summary>
    public void ShowNotification(string title, string text)
    {
        if (_disposed || _hwnd == IntPtr.Zero) return;

        var data = CreateIconData();
        data.uFlags = NIF_INFO;
        data.uVersion = NOTIFYICON_VERSION_4;
        data.szInfoTitle = title;
        data.szInfo = text;
        data.dwInfoFlags = NIIF_USER | NIIF_LARGE_ICON;
        data.hBalloonIcon = _icon;
        Shell_NotifyIcon(NIM_MODIFY, ref data);
    }

    private IntPtr WndProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == _taskbarCreatedMessage && _taskbarCreatedMessage != 0)
        {
            // 资源管理器重启后重新注册图标
            var data = CreateIconData();
            Shell_NotifyIcon(NIM_ADD, ref data);
            data.uVersion = NOTIFYICON_VERSION_4;
            Shell_NotifyIcon(NIM_SETVERSION, ref data);
            return IntPtr.Zero;
        }

        if (msg == WM_TRAY)
        {
            var e = (int)((long)lParam & 0xFFFF);
            switch (e)
            {
                case WM_LBUTTONUP:
                case WM_LBUTTONDBLCLK:
                    _onOpen();
                    return IntPtr.Zero;
                case WM_RBUTTONUP:
                case WM_CONTEXTMENU:
                    ShowMenu();
                    return IntPtr.Zero;
            }
        }

        return DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private void ShowMenu()
    {
        var (isOn, _) = SafeState();
        var menu = CreatePopupMenu();
        AppendMenu(menu, MF_STRING, ID_OPEN, I18n.T("tray.open"));
        AppendMenu(menu, MF_SEPARATOR, 0, "");
        AppendMenu(menu, MF_STRING, ID_TOGGLE, isOn ? I18n.T("tray.close") : I18n.T("tray.openHotspot"));
        AppendMenu(menu, MF_SEPARATOR, 0, "");
        AppendMenu(menu, MF_STRING, ID_EXIT, I18n.T("tray.exit"));

        GetCursorPos(out var pt);
        SetForegroundWindow(_hwnd);
        var cmd = TrackPopupMenuEx(menu, TPM_RETURNCMD | TPM_RIGHTBUTTON, pt.X, pt.Y, _hwnd, IntPtr.Zero);
        PostMessage(_hwnd, WM_NULL, IntPtr.Zero, IntPtr.Zero);
        DestroyMenu(menu);

        switch (cmd)
        {
            case ID_OPEN: _onOpen(); break;
            case ID_TOGGLE: _onToggle(); break;
            case ID_EXIT: _onExit(); break;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        if (_hwnd != IntPtr.Zero)
        {
            var data = new NOTIFYICONDATA
            {
                cbSize = (uint)Marshal.SizeOf<NOTIFYICONDATA>(),
                hWnd = _hwnd,
                uID = 1
            };
            Shell_NotifyIcon(NIM_DELETE, ref data);
            DestroyWindow(_hwnd);
            _hwnd = IntPtr.Zero;
        }

        if (_icon != IntPtr.Zero)
        {
            DestroyIcon(_icon);
            _icon = IntPtr.Zero;
        }
    }

    private delegate IntPtr WndProcDelegate(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        public uint cbSize;
        public IntPtr hWnd;
        public uint uID;
        public uint uFlags;
        public uint uCallbackMessage;
        public IntPtr hIcon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szTip;
        public uint dwState;
        public uint dwStateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string szInfo;
        public uint uVersion;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string szInfoTitle;
        public uint dwInfoFlags;
        public Guid guidItem;
        public IntPtr hBalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WNDCLASSEX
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
        [MarshalAs(UnmanagedType.LPWStr)] public string? lpszMenuName;
        [MarshalAs(UnmanagedType.LPWStr)] public string lpszClassName;
        public IntPtr hIconSm;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern ushort RegisterClassEx(ref WNDCLASSEX lpwcx);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateWindowEx(uint dwExStyle, string lpClassName, string lpWindowName,
        uint dwStyle, int x, int y, int nWidth, int nHeight, IntPtr hWndParent, IntPtr hMenu, IntPtr hInstance, IntPtr lpParam);

    [DllImport("user32.dll")]
    private static extern bool DestroyWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterWindowMessage(string lpString);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern bool Shell_NotifyIcon(uint dwMessage, ref NOTIFYICONDATA lpData);

    [DllImport("user32.dll")]
    private static extern IntPtr CreatePopupMenu();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool AppendMenu(IntPtr hMenu, uint uFlags, int uIDNewItem, string lpNewItem);

    [DllImport("user32.dll")]
    private static extern bool DestroyMenu(IntPtr hMenu);

    [DllImport("user32.dll")]
    private static extern int TrackPopupMenuEx(IntPtr hMenu, uint fuFlags, int x, int y, IntPtr hwnd, IntPtr lptpm);

    [DllImport("user32.dll")]
    private static extern bool GetCursorPos(out POINT lpPoint);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int ExtractIconEx(string lpszFile, int nIconIndex, out IntPtr phiconLarge, out IntPtr phiconSmall, int nIcons);

    [DllImport("user32.dll")]
    private static extern IntPtr LoadIcon(IntPtr hInstance, IntPtr lpIconName);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr LoadImage(IntPtr hInst, string name, uint type, int cx, int cy, uint fuLoad);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr hIcon);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr GetModuleHandle(string? lpModuleName);
}
