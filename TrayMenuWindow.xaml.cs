using System;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;
using WinRT.Interop;
using XHotspot.Services;

namespace XHotspot;

/// <summary>
/// 托盘右键菜单：独立无边框窗口，使用与主窗口一致的背景材质（云母 / 亚克力 / 纯色）与明暗主题。
/// 首次右键时创建并常驻，关闭即隐藏；空闲 30 秒后释放合成资源，下次打开时自动重建。
/// </summary>
public sealed partial class TrayMenuWindow : Window{
    private const int DwmwaWindowCornerPreference = 33;
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmWindowCornerRound = 2;
    private const uint MonitorDefaultToNearest = 0x00000002;
    private const int MdtEffectiveDpi = 0;

    private readonly IntPtr _hwnd;
    private readonly AppWindow _appWindow;
    private readonly Action _open;
    private readonly Action _toggle;
    private readonly Action _exit;
    private readonly Func<string> _backdropMode;
    private readonly Func<string> _themeMode;
    private readonly Func<bool> _isMainWindowVisible;
    private readonly Action _onDisposed;

    private DispatcherQueueTimer? _idleTimer;
    private DispatcherQueueTimer? _focusTimer;
    private bool _focusArmed;
    private bool _wasForeground;
    private bool _frameLogged;
    private bool _reclaimed;
    private DateTime _hiddenAt;
    private string _appliedMode = "";
    private bool _hiding;

    public TrayMenuWindow(Action open, Action toggle, Action exit,
        Func<string> backdropMode, Func<string> themeMode, Func<bool> isMainWindowVisible,
        Action onDisposed)
    {
        InitializeComponent();

        _open = open;
        _toggle = toggle;
        _exit = exit;
        _backdropMode = backdropMode;
        _themeMode = themeMode;
        _isMainWindowVisible = isMainWindowVisible;
        _onDisposed = onDisposed;

        _hwnd = WindowNative.GetWindowHandle(this);
        _appWindow = AppWindow;

        try
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                // 顺序不能换：先关掉可调整大小/最大化/最小化，才能去掉边框与标题栏
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = false;
                presenter.IsAlwaysOnTop = true;
                presenter.SetBorderAndTitleBar(false, false);
            }

            _appWindow.IsShownInSwitchers = false;

            RemoveWindowFrame();
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("traymenu: init failed " + ex.Message);
        }

        Activated += OnActivated;
    }

    /// <summary>
    /// 去掉窗口的非客户区边框：只留 WS_POPUP。否则系统会在内容四周画 1px 浅色边框，
    /// 在深色亚克力面板上看着就是一圈白边。
    /// </summary>
    private void RemoveWindowFrame()
    {
        var style = GetWindowLongPtr(_hwnd, GwlStyle).ToInt64();
        style &= ~(WsCaption | WsThickFrame | WsBorder | WsDlgFrame);
        style |= WsPopup;
        SetWindowLongPtr(_hwnd, GwlStyle, new IntPtr(style));
        SetWindowPos(_hwnd, IntPtr.Zero, 0, 0, 0, 0,
            SwpNoMove | SwpNoSize | SwpNoZOrder | SwpFrameChanged);
    }

    /// <summary>圆角 + 明暗模式（决定窗口 1px 边框颜色）；每次弹出前重新应用，避免显示/隐藏后被系统重置。</summary>
    private void ApplyWindowFrame()
    {
        var corner = DwmWindowCornerRound;
        var hrCorner = DwmSetWindowAttribute(_hwnd, DwmwaWindowCornerPreference, ref corner, sizeof(int));

        // 窗口自带的 1px 边框颜色跟随「沉浸式深色模式」，不设的话深色主题下会露出白边
        var dark = IsDark() ? 1 : 0;
        var hrDark = DwmSetWindowAttribute(_hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int));

        if (!_frameLogged)
        {
            _frameLogged = true;
            Diagnostics.Log.Write($"traymenu: frame corner=0x{hrCorner:X} dark=0x{hrDark:X}");
        }
    }

    /// <summary>在屏幕坐标处弹出菜单；靠近屏幕边缘时自动向内翻转。</summary>
    public void ShowAt(int screenX, int screenY, bool isOn)
    {
        OpenText.Text = I18n.T("tray.open");
        ToggleText.Text = isOn ? I18n.T("tray.close") : I18n.T("tray.openHotspot");
        ExitText.Text = I18n.T("tray.exit");

        // 菜单项内容是图标 + 文字，需显式给出无障碍名称
        AutomationProperties.SetName(OpenItem, OpenText.Text);
        AutomationProperties.SetName(ToggleItem, ToggleText.Text);
        AutomationProperties.SetName(ExitItem, ExitText.Text);

        ApplyTheme();
        ApplyBackdrop();
        _hiding = false;

        RootGrid.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        var desired = RootGrid.DesiredSize;

        var scale = 1.0;
        var hmon = MonitorFromPoint(new POINT { X = screenX, Y = screenY }, MonitorDefaultToNearest);
        if (GetDpiForMonitor(hmon, MdtEffectiveDpi, out var dpiX, out _) == 0 && dpiX > 0)
            scale = dpiX / 96.0;

        var width = (int)Math.Round(Math.Max(desired.Width, 120) * scale);
        var height = (int)Math.Round(Math.Max(desired.Height, 60) * scale);

        var info = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
        if (GetMonitorInfo(hmon, ref info))
        {
            if (screenX + width > info.rcWork.Right) screenX -= width;
            if (screenY + height > info.rcWork.Bottom) screenY -= height;
            screenX = Math.Max(screenX, info.rcWork.Left);
            screenY = Math.Max(screenY, info.rcWork.Top);
        }

        _appWindow.MoveAndResize(new RectInt32(screenX, screenY, width, height));
        ApplyWindowFrame();
        Activate();
        ApplyWindowFrame();
        // 托盘右键已经给本进程一次输入，这里再显式提权前景，避免首次点击只用于激活
        SetForegroundWindow(_hwnd);

        // 个别场景下窗口拿不到前台时不会触发 Deactivated，用轻量轮询兜底，保证点外面一定收起
        _focusTimer ??= CreateFocusTimer();
        _focusArmed = false;
        _wasForeground = false;
        _focusTimer.Start();

        _idleTimer ??= CreateIdleTimer();
        _idleTimer.Stop();
        _reclaimed = false;
        _idleTimer.Start();
    }

    private DispatcherQueueTimer CreateFocusTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(250);
        timer.IsRepeating = true;
        timer.Tick += (_, _) =>
        {
            if (!_appWindow.IsVisible)
            {
                timer.Stop();
                return;
            }

            // 第一拍留给激活完成，避免刚弹出就被判定为失焦
            if (!_focusArmed)
            {
                _focusArmed = true;
                return;
            }

            if (GetForegroundWindow() == _hwnd)
            {
                _wasForeground = true;
                return;
            }

            // 只有确实拿到过前台又丢失时才收起；从未激活成功（如无前台权限）就保持可见，避免误关
            if (_wasForeground) HideMenu();
        };
        return timer;
    }

    private DispatcherQueueTimer CreateIdleTimer()
    {
        var timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromSeconds(30);
        timer.IsRepeating = true;
        timer.Tick += (_, _) =>
        {
            if (_appWindow.IsVisible)
            {
                timer.Stop();
                return;
            }

            if (!_reclaimed)
            {
                _reclaimed = true;
                ReclaimWhenIdle();
            }

            // 空闲 5 分钟后彻底销毁窗口，省下 XAML 岛与合成资源；下次右键时重新创建
            if (DateTime.UtcNow - _hiddenAt >= TimeSpan.FromMinutes(5))
            {
                timer.Stop();
                _focusTimer?.Stop();
                Diagnostics.Log.Write("traymenu: disposed after idle");
                _onDisposed();
                try { Close(); } catch { }
            }
        };
        return timer;
    }

    /// <summary>空闲后释放亚克力/云母的合成资源；主窗口也不可见时顺带回收工作集。</summary>
    private void ReclaimWhenIdle()
    {
        if (_appWindow.IsVisible) return;

        try
        {
            SystemBackdrop = null;
            _appliedMode = "";

            if (!_isMainWindowVisible()) EmptyWorkingSet(GetCurrentProcess());
            Diagnostics.Log.Write("traymenu: idle, backdrop released");
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("traymenu: reclaim failed " + ex.Message);
        }
    }

    private void OnActivated(object sender, WindowActivatedEventArgs e)
    {
        if (e.WindowActivationState == WindowActivationState.Deactivated) HideMenu();
    }

    private void OnEscapeInvoked(KeyboardAccelerator sender, KeyboardAcceleratorInvokedEventArgs args)
    {
        args.Handled = true;
        HideMenu();
    }

    private void HideMenu()
    {
        if (_hiding) return;
        _hiding = true;

        try { _appWindow.Hide(); } catch { }

        _focusTimer?.Stop();
        _hiddenAt = DateTime.UtcNow;
        _idleTimer?.Stop();
        _idleTimer?.Start();
    }

    private void OpenItem_Click(object sender, RoutedEventArgs e)
    {
        Diagnostics.Log.Write("traymenu: open panel");
        Invoke(_open);
    }

    private void ToggleItem_Click(object sender, RoutedEventArgs e)
    {
        Diagnostics.Log.Write("traymenu: toggle hotspot");
        Invoke(_toggle);
    }

    private void ExitItem_Click(object sender, RoutedEventArgs e)
    {
        Diagnostics.Log.Write("traymenu: exit");
        Invoke(_exit);
    }

    private void Invoke(Action action)
    {
        HideMenu();
        try { action(); }
        catch (Exception ex) { Diagnostics.Log.Write("traymenu: action failed " + ex.Message); }
    }

    private void ApplyTheme()
    {
        RootGrid.RequestedTheme = _themeMode() switch
        {
            "light" => ElementTheme.Light,
            "dark" => ElementTheme.Dark,
            _ => ElementTheme.Default
        };
    }

    private void ApplyBackdrop()
    {
        var mode = _backdropMode();
        if (mode == _appliedMode) return;
        _appliedMode = mode;

        try
        {
            if (string.Equals(mode, "solid", StringComparison.Ordinal))
            {
                SystemBackdrop = null;
                RootGrid.Background = new SolidColorBrush(IsDark()
                    ? Color.FromArgb(255, 32, 32, 32)
                    : Color.FromArgb(255, 243, 243, 243));
                return;
            }

            RootGrid.Background = null;

            SystemBackdrop = string.Equals(mode, "acrylic", StringComparison.Ordinal) || !MicaController.IsSupported()
                ? new DesktopAcrylicBackdrop()
                : new MicaBackdrop();
        }
        catch
        {
            // 材质不可用时退回跟随主题的纯色，保证文字可读
            SystemBackdrop = null;
            RootGrid.Background = new SolidColorBrush(IsDark()
                ? Color.FromArgb(255, 32, 32, 32)
                : Color.FromArgb(255, 243, 243, 243));
        }
    }

    private bool IsDark()
    {
        var mode = _themeMode();
        return mode == "dark" || (mode != "light" && Application.Current.RequestedTheme == ApplicationTheme.Dark);
    }

    #region Win32

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MONITORINFO
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct POINT
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromPoint(POINT pt, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFO lpmi);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private const int GwlStyle = -16;
    private const long WsPopup = unchecked((long)0x80000000);
    private const long WsCaption = 0x00C00000;
    private const long WsThickFrame = 0x00040000;
    private const long WsBorder = 0x00800000;
    private const long WsDlgFrame = 0x00400000;
    private const uint SwpNoSize = 0x0001;
    private const uint SwpNoMove = 0x0002;
    private const uint SwpNoZOrder = 0x0004;
    private const uint SwpFrameChanged = 0x0020;

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindowLongPtr(IntPtr hWnd, int nIndex);

    [DllImport("user32.dll")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hWnd, int nIndex, IntPtr dwNewLong);

    [DllImport("user32.dll")]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter,
        int x, int y, int cx, int cy, uint flags);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hWnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    #endregion
}
