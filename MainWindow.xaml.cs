using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Text;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;
using Windows.UI;
using Windows.UI.ViewManagement;
using XHotspot.Services;
using WinRT.Interop;

namespace XHotspot;

public sealed partial class MainWindow : Window
{
    private const int WindowWidth = 960;
    private const int WindowHeight = 600;
    private const double NavExpandedWidth = 144;
    private const double NavCollapsedWidth = 48;
    private const string AppVersion = "0.8.9";

    private readonly AppWindow _appWindow;
    private readonly TetheringService _tether = new();
    private readonly LocalAccessPoint _localAp = new();
    private readonly TrafficMonitor _traffic = new();
    private readonly ScreenGuard _screenGuard = new();
    private readonly AppSettings _settings;
    private readonly DispatcherQueueTimer _timer;
    private readonly List<SourceOption> _sourceOptions = new();
    private readonly List<DeviceRow> _rows = new();
    private readonly ObservableCollection<ActivityItem> _activities = new();
    private Dictionary<string, string>? _deviceBaseline;

    /// <summary>上一次的联网状态；null 表示尚未取样（首次只记录基线，不产生活动）。</summary>
    private bool? _lastNetworkOnline;

    /// <summary>「自动关闭」可选的无人连接时长（分钟）。</summary>
    private static readonly int[] AutoOffChoices = { 5, 10, 15, 30 };

    private int _idleSeconds;
    private bool _autoOffPending;
    private readonly HashSet<string> _blockedIps = new(StringComparer.OrdinalIgnoreCase);
    private IReadOnlyList<string> _lastSources = Array.Empty<string>();
    private TrayIcon? _tray;
    private TrayMenuWindow? _trayMenu;
    private long _lastDeviceRefresh;

    // 常驻画笔：避免每秒刷新时反复 new SolidColorBrush，原生合成资源会累积
    private readonly SolidColorBrush _brushOn = new(Color.FromArgb(255, 30, 158, 82));
    private readonly SolidColorBrush _brushWaiting = new(Color.FromArgb(255, 214, 150, 0));
    private readonly SolidColorBrush _brushOff = new(Color.FromArgb(255, 154, 160, 166));
    private DesktopBackdropCapture.Result? _desktopBackdrop;
    private readonly bool _autoStarted;
    private bool _narrowLayout;
    private bool _navAutoCollapsed;
    private double _dpiScale = 1.0;
    private DispatcherQueueTimer? _sizeSaveTimer;

    // 底图跟随窗口移动：拦截 WM_WINDOWPOSCHANGING，在窗口真正移动前同步偏移
    private IntPtr _windowHandle;
    private IntPtr _oldWndProc;
    private WndProcDelegate? _windowProcDelegate;
    private int _clientOffsetX;
    private int _clientOffsetY;
    private double _backdropScale = 1.0;

    private string _page = "overview";
    private bool _navCollapsed;
    private bool _desiredOn;
    private bool _busy;
    private bool _exiting;
    private bool _suppressToggleEvents = true;
    private bool _suppressSourceEvents = true;
    private bool _suppressBandEvents;
    private bool _suppressUsageEvents = true;
    private UsageRange _usageRange = UsageRange.Today;
    private readonly List<UsageColumn> _usageColumns = new();
    private double _usageAreaHeight = 104;
    private DateTime _localRetryAfter = DateTime.MinValue;
    private int _tickCounter;
    private readonly Stopwatch _uptime = new();
    private bool _isWindowVisible;
    private bool _backdropApplied;
    private DateTime _lastAutoOffAt = DateTime.UtcNow;
    private CancellationTokenSource? _hiddenTrimCts;

    public MainWindow(bool startHidden, DesktopBackdropCapture.Result? desktopBackdrop = null, bool autoStarted = false)
    {
        try
        {
            Diagnostics.Log.Write("ui: ctor begin");
            InitializeComponent();
            Diagnostics.Log.Write("ui: xaml loaded");

            _desktopBackdrop = desktopBackdrop;
            _autoStarted = autoStarted;
            _settings = AppSettings.Load();
            I18n.Configure(_settings.Language);
            _appWindow = AppWindow;

            InitUsageChart();
            Diagnostics.Log.Write("ui: chart ok");

            ConfigureWindow();
            InitDefaults();
            LoadSettingsIntoUi();
            Diagnostics.Log.Write("ui: defaults ok");

            ApplyTheme();
            if (!startHidden)
            {
                ApplyBackdrop();
                _backdropApplied = true;
            }
            Diagnostics.Log.Write("ui: theme/backdrop ok");

            _tray = new TrayIcon(ShowFromTray,
                (x, y) => DispatcherQueue.TryEnqueue(() => ShowTrayMenu(x, y)),
                () => (IsHotspotOn, UseLocalAp ? 0 : _tether.ClientCount));
            Diagnostics.Log.Write("ui: tray ok");

            _timer = DispatcherQueue.CreateTimer();
            _timer.Interval = TimeSpan.FromSeconds(1);
            _timer.Tick += OnTick;
            _timer.Start();

            RootGrid.ActualThemeChanged += (_, _) =>
            {
                UpdateTitleBarColors();
                StyleNav();
                ApplyWallpaperTint();
                ApplySolidBase();
            };

            RootGrid.Loaded += (_, _) =>
            {
                SyncClientSizeToDpi();
                UpdateBackdropPlacement();
                UpdateNavIndicator(false);
                ApplyResponsiveLayout();
            };
            RootGrid.SizeChanged += (_, _) =>
            {
                UpdateBackdropPlacement();
                ApplyResponsiveLayout();
            };
            _appWindow.Changed += (_, args) =>
            {
                if (args.DidPositionChange || args.DidSizeChange)
                    UpdateBackdropPlacement();

                if (args.DidSizeChange)
                    ScheduleWindowSizeSave();
            };
            Activated += (_, e) =>
                InactiveTint.Visibility = e.WindowActivationState == WindowActivationState.Deactivated
                    ? Visibility.Visible
                    : Visibility.Collapsed;
            ActivityList.ItemsSource = _activities;

            _suppressToggleEvents = false;
            ApplyLanguage();
            SelectPage("overview");
            SetNavCollapsed(true);

            Diagnostics.Log.Write("ui: ctor done, initializing");
            _ = InitializeAsync(startHidden);
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("ctor: FAILED " + ex);
            throw;
        }
    }

    // ---------- 窗口外观 ----------

    private void ConfigureWindow()
    {
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(TitleBarGrid);

        try
        {
            var iconPath = Path.Combine(AppContext.BaseDirectory, "Assets", "app.ico");
            if (File.Exists(iconPath)) _appWindow.SetIcon(iconPath);
        }
        catch { }

        try
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.IsResizable = true;
                presenter.IsMaximizable = true;
                presenter.IsMinimizable = true;
                presenter.PreferredMinimumHeight = 400;
            }

            var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            _dpiScale = dpi <= 0 ? 1.0 : dpi / 96.0;
            ApplyMinimumWidth();

            var (windowWidth, windowHeight) = ResolveInitialWindowSize();
            _appWindow.Resize(new SizeInt32(
                (int)Math.Round(windowWidth * _dpiScale),
                (int)Math.Round(windowHeight * _dpiScale)));
        }
        catch { }

        UpdateTitleBarColors();
        InstallMoveHook();
        _appWindow.Closing += OnWindowClosing;
    }

    /// <summary>
    /// 挂钩窗口过程：拖动时 XAML 的位置更新总是晚一帧，导致底图跟不上窗口。
    /// 在 WM_WINDOWPOSCHANGING 里用即将生效的新位置同步底图偏移，消除延迟与抖动。
    /// </summary>
    private void InstallMoveHook()
    {
        try
        {
            _windowHandle = WinRT.Interop.WindowNative.GetWindowHandle(this);
            if (_windowHandle == IntPtr.Zero) return;

            _windowProcDelegate = WindowProc;
            _oldWndProc = SetWindowLongPtr(_windowHandle, GwlWndProc,
                Marshal.GetFunctionPointerForDelegate(_windowProcDelegate));

            _screenGuard.Attach(_windowHandle);
        }
        catch { }
    }

    private IntPtr WindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam)
    {
        _screenGuard.HandleMessage(msg, wParam, lParam);

        if (msg == WmWindowPosChanging)
        {
            try
            {
                var pos = Marshal.PtrToStructure<WindowPos>(lParam);
                if ((pos.Flags & SwpNoMove) == 0)
                {
                    // pos 为即将生效的窗口坐标（物理像素），换算成客户区左上角后再偏移底图
                    ApplyBackdropOffset(pos.X + _clientOffsetX, pos.Y + _clientOffsetY);
                }
            }
            catch { }
        }

        var result = _oldWndProc == IntPtr.Zero
            ? DefWindowProc(hwnd, msg, wParam, lParam)
            : CallWindowProc(_oldWndProc, hwnd, msg, wParam, lParam);

        // AppWindow 的最小尺寸按物理像素处理，这里统一换算成当前 DPI 下的最小宽度
        if (msg == WmGetMinMaxInfo)
        {
            try
            {
                var info = Marshal.PtrToStructure<MinMaxInfo>(lParam);
                var minWidth = MinWindowWidthPx;
                if (info.MinTrackSize.X < minWidth)
                {
                    info.MinTrackSize.X = minWidth;
                    Marshal.StructureToPtr(info, lParam, false);
                }
            }
            catch { }
        }

        return result;
    }

    /// <summary>窗口最小宽度固定按物理像素（470px）应用，不随显示器缩放变化。</summary>
    private void ApplyMinimumWidth()
    {
        try
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter)
                presenter.PreferredMinimumWidth = MinWindowWidthPx;
        }
        catch { }
    }

    /// <summary>
    /// 首次启动（配置里没有保存过尺寸）用默认 960x600；之后沿用用户上次调整的大小，
    /// 并按当前显示器工作区做上限约束，避免换了小屏幕后窗口超出可视区域。
    /// 这里用「窗口外框尺寸」而不是客户区，避免自定义标题栏加入前后客户区高度不一致。
    /// </summary>
    private (double width, double height) ResolveInitialWindowSize()
    {
        double width = WindowWidth;
        double height = WindowHeight;

        if (_settings.WindowWidth > 0 && _settings.WindowHeight > 0)
        {
            width = _settings.WindowWidth;
            height = _settings.WindowHeight;
        }

        try
        {
            var scale = _dpiScale > 0 ? _dpiScale : 1.0;
            var area = DisplayArea.GetFromWindowId(_appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
            var maxWidth = Math.Max(MinWindowWidthPx / scale, area.Width / scale - 16);
            var maxHeight = Math.Max(400, area.Height / scale - 16);
            width = Math.Clamp(width, MinWindowWidthPx / scale, maxWidth);
            height = Math.Clamp(height, 400, maxHeight);
        }
        catch { }

        return (width, height);
    }

    /// <summary>用户调整窗口大小后延迟保存，避免拖动过程中频繁写配置。</summary>
    private void ScheduleWindowSizeSave()
    {
        try
        {
            // 最大化/最小化不算用户设定的大小
            if (_appWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State != OverlappedPresenterState.Restored)
                return;

            if (_sizeSaveTimer is null)
            {
                _sizeSaveTimer = DispatcherQueue.CreateTimer();
                _sizeSaveTimer.Interval = TimeSpan.FromMilliseconds(600);
                _sizeSaveTimer.IsRepeating = false;
                _sizeSaveTimer.Tick += (_, _) => SaveWindowSize();
            }

            _sizeSaveTimer.Stop();
            _sizeSaveTimer.Start();
        }
        catch { }
    }

    private void SaveWindowSize()
    {
        try
        {
            if (_appWindow.Presenter is OverlappedPresenter presenter &&
                presenter.State != OverlappedPresenterState.Restored)
                return;

            var scale = _dpiScale > 0 ? _dpiScale : 1.0;
            var size = _appWindow.Size;
            var width = size.Width / scale;
            var height = size.Height / scale;

            if (width < 320 || height < 240) return;
            if (Math.Abs(width - _settings.WindowWidth) < 0.5 &&
                Math.Abs(height - _settings.WindowHeight) < 0.5)
                return;

            _settings.WindowWidth = Math.Round(width);
            _settings.WindowHeight = Math.Round(height);
            _settings.Save();
        }
        catch { }
    }

    /// <summary>显示器缩放比例变化时按新的 DPI 重设客户区，避免内容被裁切。</summary>
    private void SyncClientSizeToDpi()
    {
        try
        {
            var dpi = GetDpiForWindow(WinRT.Interop.WindowNative.GetWindowHandle(this));
            if (dpi <= 0) return;

            var scale = dpi / 96.0;
            if (Math.Abs(scale - _dpiScale) < 0.001) return;

            var client = _appWindow.ClientSize;
            var dipWidth = client.Width / _dpiScale;
            var dipHeight = client.Height / _dpiScale;
            _dpiScale = scale;
            ApplyMinimumWidth();

            _appWindow.ResizeClient(new SizeInt32(
                (int)Math.Round(dipWidth * scale),
                (int)Math.Round(dipHeight * scale)));
        }
        catch { }
    }

    private void UpdateTitleBarColors()
    {
        try
        {
            if (!AppWindowTitleBar.IsCustomizationSupported()) return;

            var dark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark;
            var titleBar = _appWindow.TitleBar;
            titleBar.ButtonBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonInactiveBackgroundColor = Microsoft.UI.Colors.Transparent;
            titleBar.ButtonForegroundColor = dark ? Microsoft.UI.Colors.White : Color.FromArgb(255, 32, 32, 32);
            titleBar.ButtonHoverBackgroundColor = dark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0);
            titleBar.ButtonPressedBackgroundColor = dark ? Color.FromArgb(48, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0);
        }
        catch { }
    }

    private void ApplyBackdrop()
    {
        var acrylic = string.Equals(_settings.Backdrop, "acrylic", StringComparison.Ordinal);
        var solid = string.Equals(_settings.Backdrop, "solid", StringComparison.Ordinal);

        // 云母模式额外铺一层桌面截图，动态壁纸环境下也能看到真实的桌面色彩
        BackdropHost.Visibility = acrylic || solid ? Visibility.Collapsed : Visibility.Visible;
        WallpaperTint.Visibility = BackdropHost.Visibility;
        BackdropBase.Visibility = acrylic ? Visibility.Collapsed : Visibility.Visible;

        if (solid)
        {
            ApplySolidBase();
        }
        else if (!acrylic)
        {
            ApplyWallpaperTint();
            LoadBackdrop();
        }

        try
        {
            if (acrylic)
            {
                SystemBackdrop = new DesktopAcrylicBackdrop();
                return;
            }

            if (solid)
            {
                SystemBackdrop = null;
                return;
            }

            SystemBackdrop = MicaController.IsSupported()
                ? new MicaBackdrop()
                : new DesktopAcrylicBackdrop();
        }
        catch
        {
            try { SystemBackdrop = acrylic || solid ? null : new DesktopAcrylicBackdrop(); } catch { }
        }
    }

    /// <summary>「常规」材质：不使用云母/亚克力，只铺一层跟随主题的纯色。</summary>
    private void ApplySolidBase()
    {
        if (!string.Equals(_settings.Backdrop, "solid", StringComparison.Ordinal)) return;

        var dark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark;
        BackdropBase.Background = new SolidColorBrush(dark
            ? Color.FromArgb(255, 32, 32, 32)
            : Color.FromArgb(255, 243, 243, 243));
    }

    private void ApplyWallpaperTint()
    {
        var dark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark;
        WallpaperTint.Background = new SolidColorBrush(dark
            ? Color.FromArgb(0xD0, 6, 7, 10)
            : Color.FromArgb(0xD2, 244, 245, 248));
    }

    private void LoadBackdrop()
    {
        if (_desktopBackdrop is { Ok: true })
        {
            try
            {
                var bitmap = new WriteableBitmap(_desktopBackdrop.Width, _desktopBackdrop.Height);
                using (var stream = bitmap.PixelBuffer.AsStream())
                {
                    stream.Write(_desktopBackdrop.Pixels, 0, _desktopBackdrop.Pixels.Length);
                }

                WallpaperLayer.Source = bitmap;

                // 底图未覆盖到的区域（窗口超出屏幕边缘时）用壁纸平均色兜底，避免出现纯黑块
                long b = 0, g = 0, r = 0;
                var pixels = _desktopBackdrop.Pixels;
                for (var i = 0; i + 3 < pixels.Length; i += 4)
                {
                    b += pixels[i];
                    g += pixels[i + 1];
                    r += pixels[i + 2];
                }
                var count = Math.Max(1, pixels.Length / 4);
                BackdropBase.Background = new SolidColorBrush(Color.FromArgb(255,
                    (byte)(r / count), (byte)(g / count), (byte)(b / count)));

                UpdateBackdropPlacement();
                return;
            }
            catch { }
        }

        LoadWallpaperFallback();
    }

    /// <summary>把底图按 1:1 对齐到窗口所在的屏幕区域（不拉伸，只显示对应部分）。</summary>
    private void UpdateBackdropPlacement()
    {
        if (WallpaperLayer.Source is null) return;

        try
        {
            var hostWidth = BackdropHost.ActualWidth;
            var hostHeight = BackdropHost.ActualHeight;

            // 抓屏失败时的兜底图：直接铺满窗口
            if (_desktopBackdrop is not { Ok: true })
            {
                WallpaperLayer.Width = hostWidth;
                WallpaperLayer.Height = hostHeight;
                Canvas.SetLeft(WallpaperLayer, 0);
                Canvas.SetTop(WallpaperLayer, 0);
                return;
            }

            var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            var dpi = GetDpiForWindow(hwnd);
            var scale = dpi <= 0 ? 1.0 : dpi / 96.0;

            // 尺寸只在 DPI 变化时改动，拖动窗口时仅平移，避免每帧重新布局造成抖动
            var width = _desktopBackdrop.ScreenWidth / scale;
            var height = _desktopBackdrop.ScreenHeight / scale;
            if (double.IsNaN(WallpaperLayer.Width) || Math.Abs(WallpaperLayer.Width - width) > 0.5)
                WallpaperLayer.Width = width;
            if (double.IsNaN(WallpaperLayer.Height) || Math.Abs(WallpaperLayer.Height - height) > 0.5)
                WallpaperLayer.Height = height;

            var origin = new NativePoint();
            ClientToScreen(hwnd, ref origin);

            // 记录客户区相对窗口矩形的偏移，供拖动时同步平移底图
            _backdropScale = scale;
            if (GetWindowRect(hwnd, out var windowRect))
            {
                _clientOffsetX = origin.X - windowRect.Left;
                _clientOffsetY = origin.Y - windowRect.Top;
            }

            ApplyBackdropOffset(origin.X, origin.Y);
        }
        catch { }
    }

    /// <summary>按客户区屏幕坐标放置底图（物理像素 → DIP）。</summary>
    private void ApplyBackdropOffset(int clientX, int clientY)
    {
        if (WallpaperLayer.Source is null || _desktopBackdrop is not { Ok: true }) return;

        var scale = _backdropScale <= 0 ? 1.0 : _backdropScale;
        var x = (_desktopBackdrop.ScreenLeft - clientX) / scale;
        var y = (_desktopBackdrop.ScreenTop - clientY) / scale;

        var left = Canvas.GetLeft(WallpaperLayer);
        var top = Canvas.GetTop(WallpaperLayer);
        if (double.IsNaN(left) || Math.Abs(left - x) > 0.001) Canvas.SetLeft(WallpaperLayer, x);
        if (double.IsNaN(top) || Math.Abs(top - y) > 0.001) Canvas.SetTop(WallpaperLayer, y);
    }

    /// <summary>抓屏失败时的兜底：直接读系统/动态壁纸图片，铺满窗口。</summary>
    private void LoadWallpaperFallback()
    {
        if (WallpaperLayer.Source is not null) return;

        var path = FindWallpaperEnginePreview() ?? GetSystemWallpaperPath();
        if (string.IsNullOrEmpty(path)) return;

        try
        {
            WallpaperLayer.Width = double.NaN;
            WallpaperLayer.Height = double.NaN;
            WallpaperLayer.Stretch = Stretch.UniformToFill;
            WallpaperLayer.Source = new BitmapImage
            {
                UriSource = new Uri(path),
                DecodePixelWidth = 24
            };
            UpdateBackdropPlacement();
        }
        catch { }
    }

    private static string? GetSystemWallpaperPath()
    {
        try
        {
            var buffer = new StringBuilder(1024);
            if (SystemParametersInfo(0x0073, (uint)buffer.Capacity, buffer, 0))
            {
                var path = buffer.ToString();
                if (File.Exists(path)) return path;
            }
        }
        catch { }
        return null;
    }

    private static string? FindWallpaperEnginePreview()
    {
        foreach (var processName in new[] { "wallpaper32", "wallpaper64" })
        {
            Process[] processes;
            try { processes = Process.GetProcessesByName(processName); }
            catch { continue; }

            foreach (var process in processes)
            {
                try
                {
                    var exePath = process.MainModule?.FileName;
                    if (string.IsNullOrEmpty(exePath)) continue;

                    var configPath = Path.Combine(Path.GetDirectoryName(exePath)!, "config.json");
                    if (!File.Exists(configPath)) continue;

                    var config = File.ReadAllText(configPath);
                    foreach (Match match in Regex.Matches(config, "\"([A-Za-z]:[^\"]+\\.pkg)\""))
                    {
                        var folder = Path.GetDirectoryName(match.Groups[1].Value.Replace('/', '\\'));
                        if (string.IsNullOrEmpty(folder)) continue;

                        var preview = Path.Combine(folder, "preview.jpg");
                        if (File.Exists(preview)) return preview;
                    }
                }
                catch { }
            }
        }

        return null;
    }

    private void ApplyTheme()
    {
        if (Content is FrameworkElement root)
        {
            root.RequestedTheme = _settings.Theme switch
            {
                "light" => ElementTheme.Light,
                "dark" => ElementTheme.Dark,
                _ => ElementTheme.Default
            };
        }

        UpdateTitleBarColors();
        StyleNav();
    }

    private void OnWindowClosing(AppWindow sender, AppWindowClosingEventArgs args)
    {
        if (_exiting) return;

        // 关闭按钮只隐藏到托盘，热点继续工作
        args.Cancel = true;
        HideToTray();
    }

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr hwnd);

    [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool SystemParametersInfo(uint uiAction, uint uiParam, StringBuilder pvParam, uint fWinIni);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint
    {
        public int X;
        public int Y;
    }

    [DllImport("user32.dll")]
    private static extern bool ClientToScreen(IntPtr hwnd, ref NativePoint point);

    private const int WmWindowPosChanging = 0x0046;
    private const int WmGetMinMaxInfo = 0x0024;
    private const int SwpNoMove = 0x0002;

    /// <summary>窗口最小宽度（物理像素，含边框），用户侧量得的宽度即为该值。</summary>
    private const int MinWindowWidthPx = 470;
    private static readonly IntPtr GwlWndProc = new(-4);

    private delegate IntPtr WndProcDelegate(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoint32
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MinMaxInfo
    {
        public NativePoint32 Reserved;
        public NativePoint32 MaxSize;
        public NativePoint32 MaxPosition;
        public NativePoint32 MinTrackSize;
        public NativePoint32 MaxTrackSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPos
    {
        public IntPtr Hwnd;
        public IntPtr HwndInsertAfter;
        public int X;
        public int Y;
        public int Cx;
        public int Cy;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeRect
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [DllImport("user32.dll")]
    private static extern bool GetWindowRect(IntPtr hwnd, out NativeRect rect);

    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")]
    private static extern IntPtr SetWindowLongPtr(IntPtr hwnd, IntPtr index, IntPtr newProc);

    [DllImport("user32.dll")]
    private static extern IntPtr CallWindowProc(IntPtr previous, IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll")]
    private static extern IntPtr DefWindowProc(IntPtr hwnd, uint msg, IntPtr wParam, IntPtr lParam);

    // ---------- 初始化 ----------

    private void InitDefaults()
    {
        if (string.IsNullOrWhiteSpace(_settings.Ssid))
        {
            var suffix = Convert.ToHexString(RandomNumberGenerator.GetBytes(2)).Substring(0, 4);
            _settings.Ssid = "HotspotX-" + suffix;
        }

        if (string.IsNullOrWhiteSpace(_settings.Passphrase) || _settings.Passphrase.Length < 8)
        {
            _settings.Passphrase = GeneratePassword();
        }

        _settings.Save();
    }

    private static string GeneratePassword()
    {
        const string alphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghijkmnpqrstuvwxyz23456789";
        var bytes = RandomNumberGenerator.GetBytes(12);
        return new string(bytes.Select(b => alphabet[b % alphabet.Length]).ToArray());
    }

    private void LoadSettingsIntoUi()
    {
        _settings.AutoStart = StartupService.IsEnabled();

        _tether.PreferredSource = string.Equals(_settings.SourceMode, "manual", StringComparison.Ordinal)
            ? _settings.SourceProfile
            : null;

        SsidBox.Text = _settings.Ssid;
        PasswordBox.Password = _settings.Passphrase;

        _lastSources = TetheringService.GetSourceProfiles();
        _suppressSourceEvents = true;
        RefreshSourceOptions();

        RefreshSettingsUi();
        RefreshBandButtons();
        ApplyTheme();

        _desiredOn = _settings.AutoStartHotspot;
    }

    private async Task InitializeAsync(bool startHidden)
    {
        try
        {
            if (!startHidden) ShowFromTray();

            // 开机自启（含静默启动）都要在通知中心弹一条常驻通知，直到用户手动清理
            if (startHidden || _autoStarted)
            {
                var title = startHidden ? I18n.T("tray.silentTitle") : I18n.T("tray.autoTitle");
                var body = startHidden ? I18n.T("tray.silentBody") : I18n.T("tray.autoBody");
                if (!AppNotifications.TryShow(title, body))
                    _tray?.ShowNotification(title, body);
            }

            if (!UseLocalAp)
            {
                Diagnostics.Log.Write("init: ensure manager");
                _tether.EnsureManager();
                Diagnostics.Log.Write("init: manager ready=" + _tether.IsReady);

                var actualSsid = _tether.Ssid;
                if (!string.IsNullOrWhiteSpace(actualSsid)) SsidBox.Text = actualSsid;
                var actualPass = _tether.Passphrase;
                if (!string.IsNullOrWhiteSpace(actualPass)) PasswordBox.Password = actualPass;
            }

            Diagnostics.Log.Write("init: refresh state");
            await _tether.RefreshStateAsync();
            Diagnostics.Log.Write("init: state refreshed");
            Diagnostics.Log.Write("init: update ui");
            UpdateUi();
            Diagnostics.Log.Write("init: ui updated");

            if (_settings.AutoStartHotspot)
            {
                Diagnostics.Log.Write("init: starting hotspot");
                await StartHotspotAsync();
                Diagnostics.Log.Write("init: hotspot started");
            }

            await RefreshDevicesAsync();
            Diagnostics.Log.Write("init: devices refreshed");
            UpdateBlacklistUi();
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("init: FAILED " + ex);
        }
    }

    // ---------- 语言与导航 ----------

    private void ApplyLanguage()
    {
        I18n.Configure(_settings.Language);

        Localizer.Apply(RootGrid);

        AppNameText.Text = I18n.T("app.name");
        Title = I18n.T("app.name");

        _suppressToggleEvents = true;
        _suppressSourceEvents = true;
        RefreshSourceOptions();
        RefreshSettingsUi();
        _suppressToggleEvents = false;

        RefreshBandButtons();
        ApplyLocalizedTooltips();
        StyleNav();
        VersionText.Text = I18n.T("set.version", AppVersion);
        AboutVersionText.Text = I18n.T("about.version", AppVersion);
        FooterVersion.Text = "v" + AppVersion;
        ConfigHint.Text = I18n.T("hint.page." + _page);

        UpdateUi();
        UpdateBlacklistUi();
        _ = RefreshDevicesAsync();
    }

    private void ApplyLocalizedTooltips()
    {
        ToolTipService.SetToolTip(NavOverviewButton, I18n.T("nav.overview"));
        ToolTipService.SetToolTip(NavDevicesButton, I18n.T("nav.devices"));
        ToolTipService.SetToolTip(NavTrafficButton, I18n.T("nav.traffic"));
        ToolTipService.SetToolTip(NavSettingsButton, I18n.T("nav.settings"));
        ToolTipService.SetToolTip(NavAboutButton, I18n.T("nav.about"));
        ToolTipService.SetToolTip(NavToggleButton, I18n.T("nav.toggle"));
        ToolTipService.SetToolTip(RefreshButton, I18n.T("dev.refresh"));
        ToolTipService.SetToolTip(RevealButton, I18n.T("cfg.showpass"));
        ToolTipService.SetToolTip(BandAutoButton, I18n.T("band.auto.tip"));
        ToolTipService.SetToolTip(Band24Button, I18n.T("band.24.tip"));
        ToolTipService.SetToolTip(Band5Button, I18n.T("band.5.tip"));
    }

    private void Nav_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement element && element.Tag is string page)
            SelectPage(page);
    }

    private void GoDevices_Click(object sender, RoutedEventArgs e) => SelectPage("devices");

    // ---------- 关于 ----------

    private bool _checkingUpdate;
    private string? _pendingUpdateUrl;

    /// <summary>检查 GitHub 上的最新发行版；有新版本时显示下载按钮。</summary>
    private async void CheckUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (_checkingUpdate) return;

        _checkingUpdate = true;
        _pendingUpdateUrl = null;
        CheckUpdateButton.IsEnabled = false;
        CheckUpdateButton.Content = I18n.T("about.check.running");
        DownloadUpdateButton.Visibility = Visibility.Collapsed;
        AboutUpdateText.Text = "";

        try
        {
            var latest = await UpdateService.GetLatestAsync();
            if (UpdateService.IsNewer(AppVersion, latest.Version))
            {
                _pendingUpdateUrl = latest.InstallerUrl ?? latest.ReleaseUrl;
                AboutUpdateText.Text = I18n.T("about.check.new", latest.Version);
                DownloadUpdateButton.Visibility = Visibility.Visible;
            }
            else
            {
                AboutUpdateText.Text = I18n.T("about.check.none", AppVersion);
            }
        }
        catch
        {
            AboutUpdateText.Text = I18n.T("about.check.fail");
        }
        finally
        {
            _checkingUpdate = false;
            CheckUpdateButton.IsEnabled = true;
            CheckUpdateButton.Content = I18n.T("about.check");
        }
    }

    private void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_pendingUpdateUrl)) return;

        try
        {
            Process.Start(new ProcessStartInfo(_pendingUpdateUrl) { UseShellExecute = true });
        }
        catch
        {
            AboutUpdateText.Text = I18n.T("about.check.fail");
        }
    }

    /// <summary>把本机日志复制到桌面，方便反馈问题时附带。</summary>
    private void ExportLogs_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var logPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XHotspot", "log.txt");
            if (!File.Exists(logPath))
            {
                ShowHint(I18n.T("about.log.empty"));
                return;
            }

            var desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            var target = Path.Combine(desktop, $"HotspotX-log-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.Copy(logPath, target, true);
            ShowHint(I18n.T("about.log.done"));
        }
        catch
        {
            ShowHint(I18n.T("about.log.fail"));
        }
    }

    private void SelectPage(string page)
    {
        _page = page;

        PageOverview.Visibility = page == "overview" ? Visibility.Visible : Visibility.Collapsed;
        PageDevices.Visibility = page == "devices" ? Visibility.Visible : Visibility.Collapsed;
        PageTraffic.Visibility = page == "traffic" ? Visibility.Visible : Visibility.Collapsed;
        PageSettings.Visibility = page == "settings" ? Visibility.Visible : Visibility.Collapsed;
        PageAbout.Visibility = page == "about" ? Visibility.Visible : Visibility.Collapsed;

        StyleNav();
        UpdateNavIndicator(true);
        ConfigHint.Text = I18n.T("hint.page." + page);

        if (page == "devices") _ = RefreshDevicesAsync();
        if (page == "traffic") DispatcherQueue.TryEnqueue(() => { LayoutChartGrid(); UpdateChart(); UpdateUsageChartHeight(); });
        if (page == "settings") RefreshSettingsUi();
    }

    private void StyleNav()
    {
        var dark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark;
        var accent = SystemAccentColor(dark);

        StyleNavItem(NavOverviewButton, NavIconOverview, NavTextOverview, _page == "overview", dark, accent);
        StyleNavItem(NavDevicesButton, NavIconDevices, NavTextDevices, _page == "devices", dark, accent);
        StyleNavItem(NavTrafficButton, NavIconTraffic, NavTextTraffic, _page == "traffic", dark, accent);
        StyleNavItem(NavSettingsButton, NavIconSettings, NavTextSettings, _page == "settings", dark, accent);
        StyleNavItem(NavAboutButton, NavIconAbout, NavTextAbout, _page == "about", dark, accent);

        NavIndicator.Background = new SolidColorBrush(accent);
        NavDivider.Background = BuildDividerBrush(accent);
    }

    private static Color SystemAccentColor(bool dark)
    {
        try
        {
            return new UISettings().GetColorValue(dark ? UIColorType.AccentLight2 : UIColorType.Accent);
        }
        catch
        {
            return dark ? Color.FromArgb(255, 96, 205, 255) : Color.FromArgb(255, 0, 103, 192);
        }
    }

    private static LinearGradientBrush BuildDividerBrush(Color accent)
    {
        Color WithAlpha(byte a) => Color.FromArgb(a, accent.R, accent.G, accent.B);

        var brush = new LinearGradientBrush { StartPoint = new Point(0.5, 0), EndPoint = new Point(0.5, 1) };
        brush.GradientStops.Add(new GradientStop { Color = WithAlpha(0), Offset = 0 });
        brush.GradientStops.Add(new GradientStop { Color = WithAlpha(0), Offset = 0.18 });
        brush.GradientStops.Add(new GradientStop { Color = WithAlpha(0x66), Offset = 0.42 });
        brush.GradientStops.Add(new GradientStop { Color = WithAlpha(0xD9), Offset = 0.5 });
        brush.GradientStops.Add(new GradientStop { Color = WithAlpha(0x66), Offset = 0.58 });
        brush.GradientStops.Add(new GradientStop { Color = WithAlpha(0), Offset = 0.82 });
        brush.GradientStops.Add(new GradientStop { Color = WithAlpha(0), Offset = 1 });
        return brush;
    }

    private void StyleNavItem(Button button, Microsoft.UI.Xaml.Shapes.Path icon, TextBlock label,
        bool selected, bool dark, Color accent)
    {
        // 不能直接取应用级画刷：它是按应用主题实例化的，浅色窗口下会拿到深色值导致文字不可见
        var normal = dark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 32, 32, 32);

        button.Background = selected
            ? new SolidColorBrush(Color.FromArgb(dark ? (byte)40 : (byte)26, accent.R, accent.G, accent.B))
            : new SolidColorBrush(Microsoft.UI.Colors.Transparent);

        icon.Stroke = new SolidColorBrush(selected ? accent : normal);
        label.Foreground = new SolidColorBrush(selected ? accent : normal);
        label.FontWeight = selected ? FontWeights.SemiBold : FontWeights.Normal;
    }

    /// <summary>选中指示条平滑滑动到当前页面，行为对齐 Windows 原生侧边栏。</summary>
    private void UpdateNavIndicator(bool animate)
    {
        var button = _page switch
        {
            "overview" => NavOverviewButton,
            "devices" => NavDevicesButton,
            "traffic" => NavTrafficButton,
            "settings" => NavSettingsButton,
            "about" => NavAboutButton,
            _ => null
        };

        if (button is null || NavItemsHost.ActualHeight <= 0) return;

        NavIndicator.Visibility = Visibility.Visible;
        var origin = button.TransformToVisual(NavItemsHost).TransformPoint(new Point(0, 0));
        var y = origin.Y + (button.ActualHeight - 16) / 2;
        // 贴在选中框内部的左边缘
        var x = origin.X + 3;

        if (!animate)
        {
            NavIndicatorTransform.X = x;
            NavIndicatorTransform.Y = y;
            return;
        }

        var storyboard = new Storyboard();
        var animation = new DoubleAnimation
        {
            To = y,
            Duration = new Duration(TimeSpan.FromMilliseconds(240)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(animation, NavIndicatorTransform);
        Storyboard.SetTargetProperty(animation, "Y");
        storyboard.Children.Add(animation);

        var slideX = new DoubleAnimation
        {
            To = x,
            Duration = new Duration(TimeSpan.FromMilliseconds(240)),
            EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(slideX, NavIndicatorTransform);
        Storyboard.SetTargetProperty(slideX, "X");
        storyboard.Children.Add(slideX);

        storyboard.Begin();
    }

    private void NavToggle_Click(object sender, RoutedEventArgs e)
    {
        // 单列（窄窗口）时不允许展开导航，只在底部提示
        if (_narrowLayout)
        {
            ShowHint(I18n.T("nav.narrow"));
            return;
        }

        _navAutoCollapsed = false;
        SetNavCollapsed(!_navCollapsed);
    }

    private int _hintToken;

    private void ShowHint(string text)
    {
        ConfigHint.Text = text;
        var token = ++_hintToken;
        _ = Task.Delay(3000).ContinueWith(_ => DispatcherQueue.TryEnqueue(() =>
        {
            if (token == _hintToken) ConfigHint.Text = I18n.T("hint.page." + _page);
        }));
    }

    private void SetNavCollapsed(bool collapsed)
    {
        _navCollapsed = collapsed;
        NavColumn.Width = new GridLength(collapsed ? NavCollapsedWidth : NavExpandedWidth);

        var textVisibility = collapsed ? Visibility.Collapsed : Visibility.Visible;
        NavHeader.Visibility = textVisibility;
        NavTextOverview.Visibility = textVisibility;
        NavTextDevices.Visibility = textVisibility;
        NavTextTraffic.Visibility = textVisibility;
        NavTextSettings.Visibility = textVisibility;
        NavTextAbout.Visibility = textVisibility;

        var buttons = new[] { NavOverviewButton, NavDevicesButton, NavTrafficButton, NavSettingsButton, NavAboutButton };
        foreach (var button in buttons)
        {
            button.HorizontalContentAlignment = collapsed ? HorizontalAlignment.Center : HorizontalAlignment.Stretch;
            button.Padding = collapsed ? new Thickness(0, 7, 0, 7) : new Thickness(9, 7, 9, 7);
            if (button.Content is Grid content) content.ColumnSpacing = collapsed ? 0 : 10;
        }

        NavToggleIcon.Glyph = collapsed ? "\uE700" : "\uE76B";

        UpdateNavIndicator(false);
    }

    // ---------- 自适应布局 ----------

    private const double NarrowBreakpoint = 620;

    private void ApplyResponsiveLayout()
    {
        if (RootGrid.ActualWidth <= 0) return;

        var narrow = RootGrid.ActualWidth < NarrowBreakpoint;
        if (narrow == _narrowLayout) return;

        if (narrow && !_navCollapsed)
        {
            _navAutoCollapsed = true;
            SetNavCollapsed(true);
        }
        else if (!narrow && _navAutoCollapsed)
        {
            _navAutoCollapsed = false;
            SetNavCollapsed(false);
        }

        _narrowLayout = narrow;
        ReflowOverview();
    }

    /// <summary>窄窗口下单列堆叠，右侧卡片排到「热点配置」之后。</summary>
    private void ReflowOverview()
    {
        OverviewLeft.Children.Clear();
        OverviewRight.Children.Clear();

        if (_narrowLayout)
        {
            OverviewLeft.Children.Add(HeroCard);
            OverviewLeft.Children.Add(ConfigCard);
            OverviewLeft.Children.Add(EcoCard);
            OverviewLeft.Children.Add(DeviceCard);
            OverviewLeft.Children.Add(SessionCard);
            OverviewLeft.Children.Add(ActivityCard);

            OverviewRightScroll.Visibility = Visibility.Collapsed;
            OverviewColLeft.Width = new GridLength(1, GridUnitType.Star);
            OverviewColRight.Width = new GridLength(0);
            PageOverview.ColumnSpacing = 0;
        }
        else
        {
            OverviewLeft.Children.Add(HeroCard);
            OverviewLeft.Children.Add(ConfigCard);
            OverviewLeft.Children.Add(EcoCard);

            OverviewRight.Children.Add(DeviceCard);
            OverviewRight.Children.Add(SessionCard);
            OverviewRight.Children.Add(ActivityCard);

            OverviewRightScroll.Visibility = Visibility.Visible;
            OverviewColLeft.Width = new GridLength(1.42, GridUnitType.Star);
            OverviewColRight.Width = new GridLength(1, GridUnitType.Star);
            PageOverview.ColumnSpacing = 12;
        }
    }

    // ---------- 设置项 ----------

    private void RefreshSettingsUi()
    {
        _suppressToggleEvents = true;

        // ComboBox 的下拉项是声明的 ComboBoxItem，逐个更新文案
        SetItemText(LanguageCombo, 0, "set.lang.system");
        SetItemText(LanguageCombo, 1, "set.lang.zh");
        SetItemText(LanguageCombo, 2, "set.lang.en");
        SetItemText(ThemeCombo, 0, "set.theme.system");
        SetItemText(ThemeCombo, 1, "set.theme.light");
        SetItemText(ThemeCombo, 2, "set.theme.dark");
        SetItemText(BackdropCombo, 0, "set.backdrop.mica");
        SetItemText(BackdropCombo, 1, "set.backdrop.acrylic");
        SetItemText(BackdropCombo, 2, "set.backdrop.solid");

        LanguageCombo.SelectedIndex = _settings.Language switch
        {
            "zh" => 1,
            "en" => 2,
            _ => 0
        };

        ThemeCombo.SelectedIndex = _settings.Theme switch
        {
            "light" => 1,
            "dark" => 2,
            _ => 0
        };

        BackdropCombo.SelectedIndex = _settings.Backdrop switch
        {
            "acrylic" => 1,
            "solid" => 2,
            _ => 0
        };

        AutoStartToggle.IsOn = _settings.AutoStart;
        SilentStartToggle.IsOn = _settings.SilentStart;
        KeepAliveToggle.IsOn = _settings.KeepAlive;
        PreventSleepToggle.IsOn = _settings.PreventSleep;
        AutoOffToggle.IsOn = _settings.AutoOffEnabled;
        var autoOffIndex = Array.IndexOf(AutoOffChoices, _settings.AutoOffMinutes);
        AutoOffMinutesCombo.SelectedIndex = autoOffIndex >= 0 ? autoOffIndex : 1;
        AutoOffMinutesCombo.IsEnabled = _settings.AutoOffEnabled;
        AutoHotspotToggle.IsOn = _settings.AutoStartHotspot;

        _suppressToggleEvents = false;
    }

    private static void SetItemText(ComboBox combo, int index, string key)
    {
        if (index < combo.Items.Count && combo.Items[index] is ComboBoxItem item)
            item.Content = I18n.T(key);
    }

    private void LanguageCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        _settings.Language = LanguageCombo.SelectedIndex switch
        {
            1 => "zh",
            2 => "en",
            _ => "system"
        };
        _settings.Save();
        ApplyLanguage();
    }

    private void ThemeCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        _settings.Theme = ThemeCombo.SelectedIndex switch
        {
            1 => "light",
            2 => "dark",
            _ => "system"
        };
        _settings.Save();
        ApplyTheme();
    }

    private void BackdropCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        _settings.Backdrop = BackdropCombo.SelectedIndex switch
        {
            1 => "acrylic",
            2 => "solid",
            _ => "mica"
        };
        _settings.Save();
        ApplyBackdrop();
    }

    // ---------- 热点操作 ----------

    private bool UseLocalAp => string.Equals(_settings.SourceMode, "off", StringComparison.Ordinal);

    private bool IsHotspotOn => _tether.IsOn || _localAp.IsOn;

    private async Task StartHotspotAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            await StartCoreAsync();
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    private async Task StartCoreAsync()
    {
        Diagnostics.Log.Write($"start: mode={_settings.SourceMode} source={_settings.SourceProfile} band={_settings.Band} local={UseLocalAp}");

        if (UseLocalAp)
        {
            // 独立局域网：先真正关闭系统热点，等待射频释放后再自行广播
            await StopSystemHotspotAsync();
            _tether.ResetManager();
            await Task.Delay(1200);

            var local = await StartLocalApAsync();
            _desiredOn = true;
            if (local.Success || _localAp.IsOn)
            {
                _uptime.Restart();
                SetHint("tether.localStarted");
                AddActivity(I18n.T("act.lan"));
            }
            else
            {
                _uptime.Reset();
                SetHint(local.Message);
            }
            return;
        }

        _localAp.Stop();

        if (!_tether.IsReady) _tether.ResetManager();

        await ApplyStoredConfigIfNeededAsync();

        if (_tether.IsOn)
        {
            _desiredOn = true;
            if (!_uptime.IsRunning) _uptime.Start();
            return;
        }

        Diagnostics.Log.Write("start: begin, ready=" + _tether.IsReady);
        var result = await _tether.StartAsync();

        // 5GHz 起不来（多为网卡/驱动不支持 5G AP），自动回退 2.4GHz 再试一次
        var fellBack = false;
        if (!result.Success && _settings.Band == (int)TetheringWiFiBand.FiveGigahertz)
        {
            Diagnostics.Log.Write("start: 5G failed, fallback to 2.4G -> " + result.Message);
            _settings.Band = (int)TetheringWiFiBand.TwoPointFourGigahertz;
            _settings.Save();

            // 5GHz 启动失败后 WLAN 服务需要一点时间回到可用状态
            await Task.Delay(1500);

            _tether.ResetManager();
            await ApplyStoredConfigIfNeededAsync();
            result = await _tether.StartAsync();
            fellBack = result.Success || _tether.IsOn;
            RefreshBandButtons();
        }

        if (!result.Success) Diagnostics.Log.Write($"start: failed msg={result.Message} on={_tether.IsOn}");
        if (result.Success || _tether.IsOn)
        {
            _desiredOn = true;
            _uptime.Restart();
            SetHint(fellBack
                ? "hint.fallback5g"
                : I18n.T("hint.sharedOn", _tether.SourceName));
            AddActivity(I18n.T("act.on", BandName((TetheringWiFiBand)_settings.Band)));
            await ApplyStoredConfigIfNeededAsync();
        }
        else
        {
            // 保持期望开启，由守护定时器在网络恢复后重试
            _desiredOn = true;
            _uptime.Reset();
            SetHint(result.Message);
            _tether.ResetManager();
        }
    }

    private async Task StopHotspotAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            await StopCoreAsync();
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    private async Task StopCoreAsync()
    {
        _desiredOn = false;
        _uptime.Reset();
        _traffic.Reset();

        await Task.Run(() => _localAp.Stop());
        await StopSystemHotspotAsync();
        SetHint("tether.off");
        AddActivity(I18n.T("act.off"), false);
    }

    /// <summary>用现有管理器真正关闭系统热点（失败时重试），释放 Wi-Fi 射频。</summary>
    private async Task StopSystemHotspotAsync()
    {
        // 管理器为空时先建立，否则读不到热点的真实状态
        if (!_tether.IsReady) _tether.EnsureManager();

        for (var i = 0; i < 3; i++)
        {
            if (!_tether.IsOn) return;

            var result = await _tether.StopAsync();
            if (!result.Success) Diagnostics.Log.Write("stop: " + result.Message);
            if (!_tether.IsOn) return;

            await Task.Delay(400);
        }

        Diagnostics.Log.Write("stop: system hotspot still on after retry");
    }

    private async Task<TetheringResult> StartLocalApAsync()
    {
        TetheringResult last = new(false, "tether.localFail");

        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                last = await Task.Run(() => _localAp.StartAsync(_settings.Ssid, _settings.Passphrase))
                    .WaitAsync(TimeSpan.FromSeconds(8));
            }
            catch (Exception ex)
            {
                Diagnostics.Log.Write("localap: timeout " + ex.Message);
                last = new TetheringResult(false, "tether.localTimeoutRetry");
            }

            if (last.Success || _localAp.IsOn) return last;

            Diagnostics.Log.Write($"localap: attempt {attempt + 1} failed: {last.Message}");
            await Task.Delay(1200);
        }

        // 连续失败：退避一段时间，交给守护定时器稍后重试
        _localRetryAfter = DateTime.UtcNow.AddSeconds(15);
        return last;
    }

    private async Task RestartHotspotAsync()
    {
        if (_busy) return;
        _busy = true;
        try
        {
            await StopCoreAsync();
            await Task.Delay(500);
            await StartCoreAsync();
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    private async Task ApplyStoredConfigIfNeededAsync()
    {
        var band = (TetheringWiFiBand)_settings.Band;
        var needSsid = !string.Equals(_tether.Ssid, _settings.Ssid, StringComparison.Ordinal);
        var needBand = _tether.CurrentBand != band;
        if (!needSsid && !needBand) return;

        var result = await _tether.ApplyConfigAsync(_settings.Ssid, _settings.Passphrase, band);
        if (!result.Success) Diagnostics.Log.Write("apply: " + result.Message);
    }

    private async void OnTick(DispatcherQueueTimer sender, object args)
    {
        var started = Environment.TickCount64;
        try
        {
            SyncClientSizeToDpi();

            // 诊断「熄屏后又自己亮」：隐藏期间记录距最后一次键鼠输入的时间；
            // 熄屏静默期间每次心跳都记，便于确认屏幕是自己亮的还是有输入。
            if (!_isWindowVisible)
            {
                var quiet = DateTime.UtcNow < _quietUntil;
                _idleTicks++;
                if (quiet || _idleTicks % 10 == 0)
                    Diagnostics.Log.Write($"idle: hidden{(quiet ? " quiet" : "")} lastInput={LastInputAgeMs()}ms");
            }

            await TickAsync();

            // 单次刷新超过 3 秒说明某个系统调用在拖慢界面线程，记下来方便定位卡顿
            var cost = Environment.TickCount64 - started;
            if (cost > 3000) Diagnostics.Log.Write($"tick: slow {cost}ms");
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("tick: FAILED " + ex);
        }
    }

    private async Task TickAsync()
    {
        _tickCounter++;

        // 断网守护：达到条件后将热点重新拉起
        if (_settings.KeepAlive && _desiredOn && !_busy && !IsHotspotOn)
        {
            if (UseLocalAp)
            {
                if (DateTime.UtcNow >= _localRetryAfter)
                {
                    _busy = true;
                    try
                    {
                        var local = await StartLocalApAsync();
                        if (local.Success || _localAp.IsOn)
                        {
                            _uptime.Restart();
                            SetHint("hint.localResumed");
                        }
                    }
                    finally
                    {
                        _busy = false;
                    }
                }
            }
            else if (!_tether.IsReady && !_tether.EnsureManager())
            {
                SetHint("hint.waitingNetwork");
            }
            else
            {
                _busy = true;
                try
                {
                    var result = await _tether.StartAsync();
                    if (result.Success || _tether.IsOn)
                    {
                        _uptime.Restart();
                        SetHint("hint.resumed");
                    }
                    else
                    {
                        _tether.ResetManager();
                    }
                }
                finally
                {
                    _busy = false;
                }
            }
        }

        if (IsHotspotOn && !_uptime.IsRunning) _uptime.Start();
        if (!IsHotspotOn) _uptime.Reset();

        await _tether.RefreshStateAsync();

        _traffic.Sample(IsHotspotOn);
        TrackNetworkActivity();
        ApplySleepBlocker();

        // 隐藏到托盘时不做界面渲染：文字排版与画笔会产生大量原生内存，长期累积会让工作集缓慢上涨
        if (_isWindowVisible) UpdateUi();

        await TrackAutoOffAsync();

        // 设备枚举：前台最多 2 秒一次，后台最多 5 秒一次；熄屏静默期间降到 30 秒，避免把屏幕唤亮
        var interval = _isWindowVisible ? 2000 : DateTime.UtcNow < _quietUntil ? 30000 : 5000;
        if (Environment.TickCount64 - _lastDeviceRefresh >= interval)
        {
            _lastDeviceRefresh = Environment.TickCount64;
            SyncSourceOptionsIfNeeded();
            await RefreshDevicesAsync();
        }
    }

    /// <summary>热点开启期间阻止系统休眠（可在设置里关闭），关闭后恢复，不影响屏幕自动关闭。</summary>
    private void ApplySleepBlocker()
    {
        SleepBlocker.SetHotspotActive(_settings.PreventSleep && IsHotspotOn);
    }

    // ---------- 界面刷新 ----------

    private string HotspotName =>
        string.IsNullOrWhiteSpace(_tether.Ssid) ? _settings.Ssid : _tether.Ssid;

    private string WithHotspotName(string status) =>
        string.IsNullOrWhiteSpace(HotspotName) ? status : $"{HotspotName} · {status}";

    private void UpdateUi()
    {
        var isOn = IsHotspotOn;
        var local = UseLocalAp;

        _suppressToggleEvents = true;
        HotspotToggle.IsOn = isOn;
        _suppressToggleEvents = false;

        if (isOn && local)
        {
            HeroTitle.Text = I18n.T("hero.title.lan");
            HeroSubtitle.Text = I18n.T("hero.sub.lan", FormatDuration(_uptime.Elapsed));
            StatusDot.Fill = _brushOn;
            StatusPillText.Text = WithHotspotName(I18n.T("status.lan"));
        }
        else if (isOn)
        {
            HeroTitle.Text = I18n.T("hero.title.on");
            HeroSubtitle.Text = I18n.T("hero.sub.on", _tether.SourceName, FormatDuration(_uptime.Elapsed));
            StatusDot.Fill = _brushOn;
            StatusPillText.Text = WithHotspotName(I18n.T("status.on"));
        }
        else if (_desiredOn)
        {
            HeroTitle.Text = I18n.T("hero.title.waiting");
            HeroSubtitle.Text = I18n.T("hero.sub.waiting");
            StatusDot.Fill = _brushWaiting;
            StatusPillText.Text = I18n.T("status.waiting");
        }
        else
        {
            HeroTitle.Text = I18n.T("hero.title.off");
            HeroSubtitle.Text = I18n.T("hero.sub.off");
            StatusDot.Fill = _brushOff;
            StatusPillText.Text = I18n.T("status.off");
        }

        HeroIcon.Glyph = "\uE701";

        if (local)
        {
            ClientCountText.Text = "—";
            ClientSubText.Text = I18n.T("stats.clients.local");
            DeviceBadge.Text = "0";
        }
        else
        {
            ClientCountText.Text = I18n.T("stats.clients.value", _tether.ClientCount);
            ClientSubText.Text = I18n.T("stats.clients.limit", _tether.MaxClients);
            DeviceBadge.Text = _tether.ClientCount.ToString();
        }

        RateText.Text = TrafficMonitor.FormatRate(_traffic.RateMbps);
        RateSubText.Text = I18n.T("stats.rate.peak", TrafficMonitor.FormatRate(_traffic.PeakMbps));
        UsageText.Text = TrafficMonitor.FormatBytes(_traffic.TotalBytes);
        UsageSubText.Text = I18n.T("stats.usage.up", TrafficMonitor.FormatBytes(_traffic.UploadBytes));

        UptimeText.Text = FormatDuration(_uptime.Elapsed);
        PeakText.Text = TrafficMonitor.FormatRate(_traffic.PeakMbps);

        TrDownNow.Text = TrafficMonitor.FormatRate(_traffic.DownMbps);
        TrUpNow.Text = TrafficMonitor.FormatRate(_traffic.UpMbps);
        TrDownTotal.Text = I18n.T("tr.sessionTotal", TrafficMonitor.FormatBytes(_traffic.SessionDownBytes));
        TrUpTotal.Text = I18n.T("tr.sessionTotal", TrafficMonitor.FormatBytes(_traffic.SessionUpBytes));

        UpdateUsageChart();

        SessionUsageText.Text = TrafficMonitor.FormatBytes(_traffic.TotalBytes);
        SessionPeakText.Text = TrafficMonitor.FormatRate(_traffic.PeakMbps);
        SessionUptimeText.Text = FormatDuration(_uptime.Elapsed);

        UpdateChart();

        if (string.IsNullOrWhiteSpace(_tether.Ssid) && SsidBox.FocusState == FocusState.Unfocused)
            SsidBox.Text = _settings.Ssid;

        if (string.IsNullOrWhiteSpace(PasswordBox.Password) && PasswordBox.FocusState == FocusState.Unfocused)
            PasswordBox.Password = _settings.Passphrase;

        _tray?.Update();
    }

    private void ChartCanvas_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        LayoutChartGrid();
        UpdateChart();
    }

    private void LayoutChartGrid()
    {
        var width = ChartCanvas.ActualWidth;
        var height = ChartCanvas.ActualHeight;
        if (width <= 0 || height <= 0) return;

        var lines = new[] { ChartLine1, ChartLine2, ChartLine3 };
        for (var i = 0; i < lines.Length; i++)
        {
            var y = height * (i + 1) / (lines.Length + 1);
            var line = lines[i];
            line.X1 = 0;
            line.Y1 = y;
            line.X2 = width;
            line.Y2 = y;
        }

        // 左侧文字刻度：顶部最大值、三条横线（3/4、1/2、1/4）与底部 0
        RateAxisCanvas.Height = height;
        Canvas.SetTop(RateAxisMax, 0);
        Canvas.SetTop(RateAxis75, height * 0.25 - 5.5);
        Canvas.SetTop(RateAxis50, height * 0.5 - 5.5);
        Canvas.SetTop(RateAxis25, height * 0.75 - 5.5);
        Canvas.SetTop(RateAxisZero, height - 11);
    }

    private void UpdateChart()
    {
        var width = ChartCanvas.ActualWidth;
        var height = ChartCanvas.ActualHeight;
        if (width <= 2 || height <= 2) return;

        var down = _traffic.DownHistory;
        var up = _traffic.UpHistory;

        var max = 1.0;
        foreach (var value in down) if (value > max) max = value;
        foreach (var value in up) if (value > max) max = value;
        max *= 1.2;

        ChartPeakText.Text = I18n.T("tr.chart.peak", TrafficMonitor.FormatRate(max));
        DownPolyline.Points = BuildChartPoints(down, width, height, max);
        UpPolyline.Points = BuildChartPoints(up, width, height, max);

        var labels = new[] { RateAxisMax, RateAxis75, RateAxis50, RateAxis25, RateAxisZero };
        var values = new[] { max, max * 0.75, max * 0.5, max * 0.25, 0 };
        var decimals = max >= 10 ? 0 : max >= 1 ? 1 : 2;
        for (var i = 0; i < labels.Length; i++)
            labels[i].Text = FormatAxisValue(values[i], decimals);
    }

    private static string FormatAxisValue(double value, int decimals)
        => decimals == 0 ? value.ToString("0") : value.ToString("F" + decimals);

    private static PointCollection BuildChartPoints(IReadOnlyList<double> values, double width, double height, double max)
    {
        var points = new PointCollection();
        if (values.Count < 2) return points;

        var step = width / 59.0;
        var start = 60 - values.Count;

        for (var i = 0; i < values.Count; i++)
        {
            var x = (start + i) * step;
            var ratio = Math.Min(1.0, values[i] / max);
            var y = height - 4 - ratio * (height - 10);
            points.Add(new Point(x, y));
        }

        return points;
    }

    // ---------- 流量用量柱状图 ----------

    private enum UsageRange { Today, ThisWeek, ThisMonth, Last7, Last30, Custom }

    private sealed class UsageBucket
    {
        public UsageBucket(string label, string date, int hour)
        {
            Label = label;
            Date = date;
            Hour = hour;
        }

        public string Label { get; }
        public string Date { get; }
        public int Hour { get; }
    }

    private sealed class UsageColumn
    {
        public UsageColumn(Grid root, Border downBar, Border upBar, UsageBucket bucket)
        {
            Root = root;
            DownBar = downBar;
            UpBar = upBar;
            Bucket = bucket;
        }

        public Grid Root { get; }
        public Border DownBar { get; }
        public Border UpBar { get; }
        public UsageBucket Bucket { get; }
    }

    private const long MinChartScaleKb = 512L * 1024;
    private const long MinChartScale = 64L * 1024 * 1024;
    private const long MinChartScaleGb = 512L * 1024 * 1024;

    private static readonly SolidColorBrush DownBarBrush = new(Color.FromArgb(255, 0, 103, 192));
    private static readonly SolidColorBrush UpBarBrush = new(Color.FromArgb(255, 30, 158, 82));
    private static readonly SolidColorBrush ChartLabelBrush = new(Color.FromArgb(255, 138, 146, 156));

    private void InitUsageChart()
    {
        _suppressUsageEvents = true;
        UsageUnitCombo.SelectedIndex = 1; // MB
        UsageCustomMode.SelectedIndex = 0;
        UsageDatePicker.Date = DateTimeOffset.Now;
        UsageTabToday.IsChecked = true;
        _suppressUsageEvents = false;

        RebuildUsageChart();
    }

    private void UsageTab_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressUsageEvents) return;

        var tabs = new[] { UsageTabToday, UsageTabWeek, UsageTabMonth, UsageTabLast7, UsageTabLast30, UsageTabCustom };
        foreach (var tab in tabs) tab.IsChecked = ReferenceEquals(tab, sender);

        _usageRange = sender switch
        {
            _ when ReferenceEquals(sender, UsageTabWeek) => UsageRange.ThisWeek,
            _ when ReferenceEquals(sender, UsageTabMonth) => UsageRange.ThisMonth,
            _ when ReferenceEquals(sender, UsageTabLast7) => UsageRange.Last7,
            _ when ReferenceEquals(sender, UsageTabLast30) => UsageRange.Last30,
            _ when ReferenceEquals(sender, UsageTabCustom) => UsageRange.Custom,
            _ => UsageRange.Today
        };

        UsageCustomPanel.Visibility = _usageRange == UsageRange.Custom
            ? Visibility.Visible
            : Visibility.Collapsed;

        if (_usageRange == UsageRange.Custom && UsageDatePicker.Date is null)
            UsageDatePicker.Date = DateTimeOffset.Now;

        RebuildUsageChart();
    }

    private void UsageUnit_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUsageEvents) return;
        UpdateUsageChart();
    }

    private void UsageCustomMode_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressUsageEvents || _usageRange != UsageRange.Custom) return;
        RebuildUsageChart();
    }

    private void UsageDate_DateChanged(CalendarDatePicker sender, CalendarDatePickerDateChangedEventArgs args)
    {
        if (_suppressUsageEvents || _usageRange != UsageRange.Custom) return;
        RebuildUsageChart();
    }

    private void UsageScroll_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        ResizeUsageColumns();
        LayoutUsageGrid();
    }

    private void RebuildUsageChart()
    {
        UsageBarsHost.Children.Clear();
        _usageColumns.Clear();

        foreach (var bucket in BuildUsageBuckets())
        {
            var root = new Grid { Height = _usageAreaHeight + 14 };
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var downBar = new Border
            {
                Width = 7,
                Height = 0,
                CornerRadius = new CornerRadius(2.5),
                Background = DownBarBrush,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            var upBar = new Border
            {
                Width = 7,
                Height = 0,
                CornerRadius = new CornerRadius(2.5),
                Background = UpBarBrush,
                VerticalAlignment = VerticalAlignment.Bottom
            };

            var bars = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 2,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Bottom
            };
            bars.Children.Add(downBar);
            bars.Children.Add(upBar);

            var label = new TextBlock
            {
                Text = bucket.Label,
                FontSize = 8,
                HorizontalAlignment = HorizontalAlignment.Center,
                Foreground = ChartLabelBrush,
                Margin = new Thickness(0, 2, 0, 0)
            };

            var area = new Grid { VerticalAlignment = VerticalAlignment.Bottom };
            area.Children.Add(bars);
            Grid.SetRow(area, 0);
            Grid.SetRow(label, 1);
            root.Children.Add(area);
            root.Children.Add(label);

            UsageBarsHost.Children.Add(root);
            _usageColumns.Add(new UsageColumn(root, downBar, upBar, bucket));
        }

        ResizeUsageColumns();
        UpdateUsageChart();
    }

    private List<UsageBucket> BuildUsageBuckets()
    {
        var buckets = new List<UsageBucket>();
        var today = DateTime.Today;

        void AddDay(DateTime date) =>
            buckets.Add(new UsageBucket($"{date.Month}/{date.Day}", date.ToString("yyyy-MM-dd"), -1));

        void AddWeek(DateTime anchor)
        {
            var monday = anchor.AddDays(-(((int)anchor.DayOfWeek + 6) % 7));
            for (var i = 0; i < 7; i++) AddDay(monday.AddDays(i));
        }

        void AddMonth(DateTime anchor)
        {
            var first = new DateTime(anchor.Year, anchor.Month, 1);
            var days = DateTime.DaysInMonth(anchor.Year, anchor.Month);
            for (var i = 0; i < days; i++) AddDay(first.AddDays(i));
        }

        void AddHours(DateTime date)
        {
            var key = date.ToString("yyyy-MM-dd");
            for (var hour = 0; hour < 24; hour++)
                buckets.Add(new UsageBucket($"{hour}:00", key, hour));
        }

        switch (_usageRange)
        {
            case UsageRange.Today:
                AddHours(today);
                break;
            case UsageRange.ThisWeek:
                AddWeek(today);
                break;
            case UsageRange.ThisMonth:
                AddMonth(today);
                break;
            case UsageRange.Last7:
                for (var i = 6; i >= 0; i--) AddDay(today.AddDays(-i));
                break;
            case UsageRange.Last30:
                for (var i = 29; i >= 0; i--) AddDay(today.AddDays(-i));
                break;
            case UsageRange.Custom:
                var anchor = (UsageDatePicker.Date ?? DateTimeOffset.Now).Date;
                switch (UsageCustomMode.SelectedIndex)
                {
                    case 1: AddWeek(anchor); break;
                    case 2: AddMonth(anchor); break;
                    default: AddHours(anchor); break;
                }
                break;
        }

        return buckets;
    }

    private void UpdateUsageChart()
    {
        if (_usageColumns.Count == 0) return;

        var count = _usageColumns.Count;
        var rxValues = new long[count];
        var txValues = new long[count];
        long max = 0;
        long downTotal = 0;
        long upTotal = 0;

        for (var i = 0; i < count; i++)
        {
            var bucket = _usageColumns[i].Bucket;
            var (rx, tx) = bucket.Hour >= 0
                ? _traffic.GetHour(bucket.Date, bucket.Hour)
                : _traffic.GetDay(bucket.Date);

            rxValues[i] = rx;
            txValues[i] = tx;
            max = Math.Max(max, Math.Max(rx, tx));
            downTotal += rx;
            upTotal += tx;
        }

        // 柱高按「最高柱 = 图表高度」铺满；刻度下限随单位变化：KB 512 KB、MB 64 MB、GB 0.5 GB
        var floor = UsageUnitCombo.SelectedIndex switch
        {
            0 => MinChartScaleKb,
            2 => MinChartScaleGb,
            _ => MinChartScale
        };
        var scale = Math.Max(max, floor);
        for (var i = 0; i < count; i++)
        {
            var column = _usageColumns[i];
            column.DownBar.Height = BarHeight(rxValues[i], scale);
            column.UpBar.Height = BarHeight(txValues[i], scale);

            ToolTipService.SetToolTip(column.Root,
                I18n.T("tr.bar.tip", column.Bucket.Label, FormatUsage(rxValues[i]), FormatUsage(txValues[i])));
        }

        UsageDownTotal.Text = FormatUsage(downTotal);
        UsageUpTotal.Text = FormatUsage(upTotal);

        LayoutUsageGrid();
        UpdateUsageAxis(scale);
    }

    /// <summary>横线刻度：三条横线分别位于柱区的 3/4、1/2、1/4 高度，左侧文字给出对应用量。</summary>
    private void LayoutUsageGrid()
    {
        var area = _usageAreaHeight;
        var width = UsageLinesCanvas.ActualWidth;

        var lines = new[] { UsageLine1, UsageLine2, UsageLine3 };
        for (var i = 0; i < lines.Length; i++)
        {
            var y = area * (i + 1) / (lines.Length + 1.0);
            lines[i].X1 = 0;
            lines[i].Y1 = y;
            lines[i].X2 = width;
            lines[i].Y2 = y;
        }

        Canvas.SetTop(UsageAxisMax, 0);
        Canvas.SetTop(UsageAxis75, area * 0.25 - 5.5);
        Canvas.SetTop(UsageAxis50, area * 0.5 - 5.5);
        Canvas.SetTop(UsageAxis25, area * 0.75 - 5.5);
        Canvas.SetTop(UsageAxisZero, area - 11);
    }

    private void UpdateUsageAxis(long scale)
    {
        var labels = new[] { UsageAxisMax, UsageAxis75, UsageAxis50, UsageAxis25, UsageAxisZero };
        var values = new[] { scale, scale * 0.75, scale * 0.5, scale * 0.25, 0 };
        for (var i = 0; i < labels.Length; i++)
            labels[i].Text = values[i] <= 0 ? "0" : FormatUsage((long)values[i]);
    }

    /// <summary>柱状图高度自适应：页面有剩余空间时把空余高度分给图表，不足时回落到默认高度。</summary>
    private void UpdateUsageChartHeight()
    {
        if (PageTraffic.Visibility != Visibility.Visible) return;

        var viewport = PageTraffic.ViewportHeight;
        var extent = PageTraffic.ExtentHeight;
        if (viewport <= 0 || extent <= 0) return;

        var target = Math.Clamp(_usageAreaHeight + (viewport - extent), 104, 240);
        if (Math.Abs(target - _usageAreaHeight) < 4) return;

        _usageAreaHeight = target;
        ApplyUsageChartHeight();
    }

    private void ApplyUsageChartHeight()
    {
        if (_usageColumns.Count == 0) return;

        var barsHeight = _usageAreaHeight + 14;
        UsageBarsHost.Height = barsHeight;
        UsageScroll.Height = barsHeight + 14;
        UsageAxisCanvas.Height = _usageAreaHeight;
        UsageLinesCanvas.Height = _usageAreaHeight;

        foreach (var column in _usageColumns) column.Root.Height = barsHeight;
        UpdateUsageChart();
    }

    private void PageTraffic_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        // 等这一轮布局完成后再测量扩展高度，避免读到旧的内容尺寸
        DispatcherQueue.TryEnqueue(UpdateUsageChartHeight);
    }

    private double BarHeight(long value, long scale)
    {
        var area = _usageAreaHeight;
        if (value <= 0 || scale <= 0) return 0;
        return Math.Max(2, area * value / scale);
    }

    private string FormatUsage(long bytes)
    {
        var unit = UsageUnitCombo.SelectedIndex switch { 0 => "KB", 2 => "GB", _ => "MB" };
        var divisor = unit switch { "KB" => 1024.0, "GB" => 1024.0 * 1024 * 1024, _ => 1024.0 * 1024 };
        // GB 数值小，保留两位小数，避免刻度出现 0.4/0.3/0.1 的粗糙取整
        var format = unit == "GB" ? "0.##" : "0.#";
        return $"{(bytes / divisor).ToString(format)} {unit}";
    }

    private void ResizeUsageColumns()
    {
        if (_usageColumns.Count == 0) return;

        var hourly = _usageColumns[0].Bucket.Hour >= 0;
        var minWidth = hourly ? 26.0 : 34.0;
        var available = UsageScroll.ActualWidth - 4;
        var width = available <= 0
            ? minWidth
            : Math.Max(minWidth, Math.Min(64, available / _usageColumns.Count));

        foreach (var column in _usageColumns) column.Root.Width = width;
    }

    private async Task RefreshDevicesAsync()
    {
        if (UseLocalAp)
        {
            _rows.Clear();
            DeviceList.ItemsSource = null;
            DeviceList.ItemsSource = _rows;
            DevicesList.ItemsSource = null;
            DevicesList.ItemsSource = _rows;
            TrafficDeviceList.ItemsSource = null;
            TrafficDeviceList.ItemsSource = _rows;

            EmptyDeviceText.Text = I18n.T("dev.localnote");
            EmptyDeviceText.Visibility = Visibility.Visible;
            DeviceEmptyText.Text = I18n.T("dev.localnote");
            DeviceEmptyText.Visibility = Visibility.Visible;
            TrafficEmptyText.Visibility = Visibility.Visible;

            DeviceBadge.Text = "0";
            DevicesPageBadge.Text = "0";
            return;
        }

        var clients = await _tether.GetClientsAsync();

        _rows.Clear();
        foreach (var client in clients)
        {
            _rows.Add(new DeviceRow
            {
                Name = client.Name,
                Mac = client.Mac,
                Ip = client.Ip,
                Blocked = _blockedIps.Contains(client.Ip),
                Blacklisted = _settings.Blocked.Any(b =>
                    string.Equals(b.Mac, client.Mac, StringComparison.OrdinalIgnoreCase))
            });
        }

        TrackDeviceActivity(clients);

        DeviceList.ItemsSource = null;
        DeviceList.ItemsSource = _rows;
        DevicesList.ItemsSource = null;
        DevicesList.ItemsSource = _rows;
        TrafficDeviceList.ItemsSource = null;
        TrafficDeviceList.ItemsSource = _rows;

        EmptyDeviceText.Text = I18n.T("dev.offline");
        EmptyDeviceText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        DeviceEmptyText.Text = I18n.T("dev.offline");
        DeviceEmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        TrafficEmptyText.Visibility = _rows.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        DeviceBadge.Text = _rows.Count.ToString();
        DevicesPageBadge.Text = _rows.Count.ToString();

        UpdateBlacklistUi();
    }

    /// <summary>对比上一次设备列表，把接入/断开写入最近活动。</summary>
    private void TrackDeviceActivity(IReadOnlyList<TetherClient> clients)
    {
        if (!IsHotspotOn)
        {
            _deviceBaseline = null;
            return;
        }

        var current = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var client in clients)
        {
            if (string.IsNullOrWhiteSpace(client.Mac)) continue;
            current[client.Mac] = string.IsNullOrWhiteSpace(client.Name) ? client.Mac : client.Name;
        }

        if (_deviceBaseline is null)
        {
            _deviceBaseline = current;
            return;
        }

        foreach (var pair in current)
            if (!_deviceBaseline.ContainsKey(pair.Key))
                AddActivity(I18n.T("act.join", pair.Value));

        foreach (var pair in _deviceBaseline)
            if (!current.ContainsKey(pair.Key))
                AddActivity(I18n.T("act.leave", pair.Value), false);

        _deviceBaseline = current;
    }

    /// <summary>无人连接计时：达到设定时长后自动关闭热点。</summary>
    private async Task TrackAutoOffAsync()
    {
        // 用真实经过时间计时，避免隐藏到托盘后降低刷新频率影响倒计时
        var now = DateTime.UtcNow;
        var elapsed = Math.Max(1, (int)Math.Round((now - _lastAutoOffAt).TotalSeconds));
        _lastAutoOffAt = now;

        if (!IsHotspotOn || !_settings.AutoOffEnabled)
        {
            _idleSeconds = 0;
            return;
        }

        var clients = Math.Max(_tether.ClientCount, _rows.Count);
        if (clients > 0)
        {
            _idleSeconds = 0;
            return;
        }

        _idleSeconds += elapsed;
        var limit = Math.Max(1, _settings.AutoOffMinutes) * 60;
        if (_idleSeconds < limit || _autoOffPending) return;

        _autoOffPending = true;
        try
        {
            _idleSeconds = 0;
            Diagnostics.Log.Write($"auto-off: no clients for {_settings.AutoOffMinutes} min");
            AddActivity(I18n.T("act.autooff", _settings.AutoOffMinutes), false);
            SetHint("hint.autooff");
            await StopHotspotAsync();
        }
        finally
        {
            _autoOffPending = false;
        }
    }

    /// <summary>电脑的网络断开/恢复时写入最近活动（每秒采样一次，仅在状态变化时记录）。</summary>
    private void TrackNetworkActivity()
    {
        bool online;
        string? name = null;

        try
        {
            var profile = NetworkInformation.GetInternetConnectionProfile();
            online = profile != null &&
                     profile.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None;
            name = profile?.ProfileName;
        }
        catch
        {
            // 查询失败时保持原状态，避免误报
            return;
        }

        if (_lastNetworkOnline is null)
        {
            _lastNetworkOnline = online;
            return;
        }

        if (online == _lastNetworkOnline) return;
        _lastNetworkOnline = online;

        if (online)
        {
            AddActivity(string.IsNullOrWhiteSpace(name)
                ? I18n.T("act.netOnPlain")
                : I18n.T("act.netOn", name));
        }
        else
        {
            AddActivity(I18n.T("act.netOff"), false);
        }
    }

    private void UpdateBlacklistUi()
    {
        var items = _settings.Blocked
            .Select(b => new BlacklistRow { Mac = b.Mac, Name = b.Name, Ip = b.Ip })
            .ToList();

        BlacklistList.ItemsSource = items;
        BlacklistBadge.Text = items.Count.ToString();
        EmptyBlacklistText.Visibility = items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void SetHint(string text, params object[] args) => ConfigHint.Text = I18n.T(text, args);

    /// <summary>记录一条「最近活动」，仅保留最近 6 条。</summary>
    private void AddActivity(string text, bool accent = true)
    {
        var dark = (Content as FrameworkElement)?.ActualTheme == ElementTheme.Dark;
        var dot = accent
            ? SystemAccentColor(dark)
            : (dark ? Color.FromArgb(255, 150, 156, 166) : Color.FromArgb(255, 160, 166, 174));

        _activities.Insert(0, new ActivityItem
        {
            Time = DateTime.Now.ToString("HH:mm"),
            Text = text,
            Dot = new SolidColorBrush(dot)
        });

        while (_activities.Count > 6) _activities.RemoveAt(_activities.Count - 1);
        EmptyActivityText.Visibility = Visibility.Collapsed;
    }

    private static string FormatDuration(TimeSpan elapsed)
    {
        if (elapsed.TotalMinutes < 1) return I18n.T("duration.seconds", Math.Max(0, (int)elapsed.TotalSeconds));
        if (elapsed.TotalHours < 1) return I18n.T("duration.minutes", (int)elapsed.TotalMinutes);
        return I18n.T("duration.hourMin", (int)elapsed.TotalHours, elapsed.Minutes);
    }

    public sealed class DeviceRow
    {
        public string Name { get; set; } = "";
        public string Mac { get; set; } = "";
        public string Ip { get; set; } = "";
        public bool Blocked { get; set; }
        public bool Blacklisted { get; set; }

        public string IpText => string.IsNullOrWhiteSpace(Ip) ? "—" : Ip;
        public string BlockLabel => I18n.T(Blocked ? "dev.blockedBtn" : "dev.blockBtn");
        public string BlacklistLabel => I18n.T(Blacklisted ? "dev.unblacklistBtn" : "dev.blacklistBtn");
        public string KickLabel => I18n.T("dev.kick");
        public string LimitLabel => I18n.T("dev.limit");
    }

    public sealed class ActivityItem
    {
        public string Time { get; set; } = "";
        public string Text { get; set; } = "";
        public Brush Dot { get; set; } = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
    }

    private sealed class BlacklistRow
    {
        public string Mac { get; set; } = "";
        public string Name { get; set; } = "";
        public string Ip { get; set; } = "";
        public string UnblockLabel => I18n.T("dev.unblacklistBtn");
    }

    // ---------- 设备控制 ----------

    private async void BlockDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not DeviceRow row) return;

        var target = !row.Blocked;
        if (!await ApplyBlockAsync(row.Ip, target, row.Name)) return;

        AddActivity(I18n.T(target ? "act.blocked" : "act.unblocked", row.Name), !target);
        await RefreshDevicesAsync();
        UpdateUi();
    }

    private async void BlacklistDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not DeviceRow row) return;

        if (!row.Blacklisted)
        {
            if (!await ApplyBlockAsync(row.Ip, true, row.Name)) return;

            _settings.Blocked.Add(new BlockedDevice { Mac = row.Mac, Name = row.Name, Ip = row.Ip });
            AddActivity(I18n.T("act.blacklist", row.Name));
        }
        else
        {
            var entry = _settings.Blocked.FirstOrDefault(b =>
                string.Equals(b.Mac, row.Mac, StringComparison.OrdinalIgnoreCase));

            if (entry is not null)
            {
                if (!string.IsNullOrWhiteSpace(entry.Ip))
                {
                    SetHint("dev.uac");
                    if (!await FirewallBlocker.SetAsync(entry.Ip, false))
                    {
                        SetHint("dev.failed");
                        return;
                    }
                    _blockedIps.Remove(entry.Ip);
                }

                _settings.Blocked.Remove(entry);
                SetHint(I18n.T("dev.unblocked", row.Name));
                AddActivity(I18n.T("act.unblacklist", row.Name), false);
            }
        }

        _settings.Save();
        await RefreshDevicesAsync();
        UpdateUi();
    }

    private async void UnblockDevice_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.Tag is not BlacklistRow row) return;

        if (!string.IsNullOrWhiteSpace(row.Ip))
        {
            SetHint("dev.uac");
            if (!await FirewallBlocker.SetAsync(row.Ip, false))
            {
                SetHint("dev.failed");
                return;
            }
            _blockedIps.Remove(row.Ip);
        }

        _settings.Blocked.RemoveAll(b => string.Equals(b.Mac, row.Mac, StringComparison.OrdinalIgnoreCase));
        _settings.Save();
        SetHint(I18n.T("dev.unblocked", row.Name));
        AddActivity(I18n.T("act.unblacklist", row.Name), false);

        await RefreshDevicesAsync();
        UpdateUi();
    }

    private async Task<bool> ApplyBlockAsync(string ip, bool block, string name)
    {
        if (string.IsNullOrWhiteSpace(ip))
        {
            SetHint("dev.noIp");
            return false;
        }

        SetHint("dev.uac");
        if (!await FirewallBlocker.SetAsync(ip, block))
        {
            SetHint("dev.failed");
            return false;
        }

        if (block) _blockedIps.Add(ip);
        else _blockedIps.Remove(ip);

        SetHint(I18n.T(block ? "dev.blocked" : "dev.unblocked", name));
        return true;
    }

    // ---------- 事件处理 ----------

    private async void HotspotToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        if (HotspotToggle.IsOn) await StartHotspotAsync();
        else await StopHotspotAsync();
    }

    private void AutoStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        var ok = StartupService.SetEnabled(AutoStartToggle.IsOn, _settings.SilentStart);
        if (!ok)
        {
            SetHint("hint.autostartFail");
            return;
        }

        _settings.AutoStart = AutoStartToggle.IsOn;
        _settings.Save();
        SetHint(AutoStartToggle.IsOn ? "hint.autostartOn" : "hint.autostartOff");
    }

    private void SilentStartToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        _settings.SilentStart = SilentStartToggle.IsOn;
        _settings.Save();

        // 已开启开机自启时同步改写启动参数，下次登录即按新方式启动
        if (StartupService.IsEnabled())
            StartupService.SetEnabled(true, _settings.SilentStart);

        SetHint(SilentStartToggle.IsOn ? "hint.silentOn" : "hint.silentOff");
    }

    private void KeepAliveToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        _settings.KeepAlive = KeepAliveToggle.IsOn;
        _settings.Save();
        SetHint(KeepAliveToggle.IsOn ? "hint.keepaliveOn" : "hint.keepaliveOff");
    }

    private int _idleTicks;

    /// <summary>熄屏静默截止时间：此之前隐藏状态不做回收、降低设备枚举频率。</summary>
    private DateTime _quietUntil = DateTime.MinValue;

    [StructLayout(LayoutKind.Sequential)]
    private struct LastInputInfo
    {
        public uint cbSize;
        public uint dwTime;
    }

    [DllImport("user32.dll")]
    private static extern bool GetLastInputInfo(ref LastInputInfo info);

    /// <summary>距离最后一次键鼠输入过了多少毫秒；-1 表示读取失败。</summary>
    private static long LastInputAgeMs()
    {
        var info = new LastInputInfo { cbSize = (uint)Marshal.SizeOf<LastInputInfo>() };
        if (!GetLastInputInfo(ref info)) return -1;

        return unchecked((uint)Environment.TickCount - info.dwTime);
    }

    private async void ScreenOff_Click(object sender, RoutedEventArgs e)
    {
        // 顺序很关键：先隐藏并完成一次回收，等界面活动彻底停下，最后才关屏。
        // 反过来做（先关屏、隐藏后再回收）时，回收引发的重绘会把刚熄灭的屏幕重新点亮。
        SetHint("hint.screenOff");
        _quietUntil = DateTime.MaxValue;   // 熄屏期间不再做任何回收，直到用户重新打开窗口
        HideToTray();

        await Task.Delay(400);             // 等隐藏动画与最后一帧结束
        await TrimNowAsync();              // 先把内存收回，避免熄屏后才发生 GC 与重绘
        await Task.Delay(600);             // 等回收后的重绘、分页活动平静下来

        SleepBlocker.TurnOffScreen();
        Diagnostics.Log.Write("screen: off posted");

        // 只有从这里（按钮）熄屏才开启守护：键鼠的链路保活空报告会点亮屏幕，检测到就重新关屏
        _screenGuard.Arm();
    }

    /// <summary>立即做一次回收：释放壁纸底图并在后台线程压缩 GC、回收工作集。</summary>
    private async Task TrimNowAsync()
    {
        try
        {
            WallpaperLayer.Source = null;
            _desktopBackdrop = null;
            _backdropApplied = false;
        }
        catch { }

        await Task.Run(() =>
        {
            try
            {
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);

                using var me = Process.GetCurrentProcess();
                EmptyWorkingSet(me.Handle);
            }
            catch { }
        });
    }

    private void AutoOffToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        _settings.AutoOffEnabled = AutoOffToggle.IsOn;
        _settings.Save();
        AutoOffMinutesCombo.IsEnabled = AutoOffToggle.IsOn;
        _idleSeconds = 0;
        SetHint(AutoOffToggle.IsOn ? "hint.autooffOn" : "hint.autooffOff");
    }

    private void AutoOffMinutes_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        var index = AutoOffMinutesCombo.SelectedIndex;
        if (index < 0 || index >= AutoOffChoices.Length) return;

        _settings.AutoOffMinutes = AutoOffChoices[index];
        _settings.Save();
        _idleSeconds = 0;
    }

    private void PreventSleepToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        _settings.PreventSleep = PreventSleepToggle.IsOn;
        _settings.Save();

        SleepBlocker.SetHotspotActive(_settings.PreventSleep && IsHotspotOn);
        SetHint(PreventSleepToggle.IsOn ? "hint.antisleepOn" : "hint.antisleepOff");
    }

    private void AutoHotspotToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_suppressToggleEvents) return;

        _settings.AutoStartHotspot = AutoHotspotToggle.IsOn;
        _settings.Save();
        SetHint(AutoHotspotToggle.IsOn ? "hint.autohotspotOn" : "hint.autohotspotOff");
    }

    private void RevealButton_Checked(object sender, RoutedEventArgs e)
    {
        PasswordBox.PasswordRevealMode = PasswordRevealMode.Visible;
        RevealIcon.Glyph = "\uE7B3";
    }

    private void RevealButton_Unchecked(object sender, RoutedEventArgs e)
    {
        PasswordBox.PasswordRevealMode = PasswordRevealMode.Hidden;
        RevealIcon.Glyph = "\uE890";
    }

    private async void ApplyConfig_Click(object sender, RoutedEventArgs e)
    {
        var ssid = SsidBox.Text.Trim();
        var pass = PasswordBox.Password;

        if (ssid.Length is < 1 or > 32)
        {
            SetHint("hint.ssidInvalid");
            return;
        }

        if (pass.Length is < 8 or > 63)
        {
            SetHint("hint.passInvalid");
            return;
        }

        ApplyButton.IsEnabled = false;
        try
        {
            if (UseLocalAp)
            {
                var oldSsid = _settings.Ssid;
                var oldPass = _settings.Passphrase;
                _settings.Ssid = ssid;
                _settings.Passphrase = pass;

                var local = await StartLocalApAsync();
                if (local.Success || _localAp.IsOn)
                {
                    _settings.Save();
                    SetHint("tether.applied");
                    AddActivity(I18n.T("act.config"));
                }
                else
                {
                    _settings.Ssid = oldSsid;
                    _settings.Passphrase = oldPass;
                    SetHint(local.Message);
                }
                return;
            }

            var result = await _tether.ApplyConfigAsync(ssid, pass, (TetheringWiFiBand)_settings.Band);
            if (result.Success)
            {
                _settings.Ssid = ssid;
                _settings.Passphrase = pass;
                _settings.Save();
                SetHint("tether.applied");
                AddActivity(I18n.T("act.config"));
            }
            else
            {
                SetHint(result.Message);
            }
        }
        finally
        {
            ApplyButton.IsEnabled = true;
            UpdateUi();
        }
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshDevicesAsync();

    // ---------- 频段与共享来源 ----------

    private void RefreshBandButtons()
    {
        _suppressBandEvents = true;
        BandAutoButton.Content = I18n.T("band.auto");
        BandAutoButton.IsChecked = _settings.Band == (int)TetheringWiFiBand.Auto;
        Band24Button.IsChecked = _settings.Band == (int)TetheringWiFiBand.TwoPointFourGigahertz;
        Band5Button.IsChecked = _settings.Band == (int)TetheringWiFiBand.FiveGigahertz;
        _suppressBandEvents = false;
    }

    private async void BandButton_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressBandEvents) return;

        var band = ReferenceEquals(sender, Band24Button)
            ? TetheringWiFiBand.TwoPointFourGigahertz
            : ReferenceEquals(sender, Band5Button)
                ? TetheringWiFiBand.FiveGigahertz
                : TetheringWiFiBand.Auto;

        _settings.Band = (int)band;
        _settings.Save();
        RefreshBandButtons();

        if (UseLocalAp)
        {
            SetHint("hint.bandLocal");
            return;
        }

        if (!IsHotspotOn)
        {
            SetHint("hint.bandSaved");
            return;
        }

        SetHint("hint.bandSwitching");
        await RestartHotspotAsync();

        if (band != TetheringWiFiBand.Auto && _tether.CurrentBand != band)
        {
            _settings.Band = (int)_tether.CurrentBand;
            _settings.Save();
            RefreshBandButtons();
            SetHint(I18n.T("hint.bandFallback", BandName(band), BandName(_tether.CurrentBand)));
            return;
        }

        SetHint("hint.bandSwitched");
    }

    private static string BandName(TetheringWiFiBand band) => band switch
    {
        TetheringWiFiBand.TwoPointFourGigahertz => "2.4GHz",
        TetheringWiFiBand.FiveGigahertz => "5GHz",
        _ => I18n.T("band.auto")
    };

    private void RefreshSourceOptions()
    {
        _suppressSourceEvents = true;

        _sourceOptions.Clear();
        _sourceOptions.Add(new SourceOption { Display = I18n.T("src.auto"), Mode = "auto" });

        foreach (var name in _lastSources)
            _sourceOptions.Add(new SourceOption { Display = name, Mode = "manual", Profile = name });

        _sourceOptions.Add(new SourceOption { Display = I18n.T("src.off"), Mode = "off" });

        SourceCombo.ItemsSource = null;
        SourceCombo.ItemsSource = _sourceOptions;

        var index = _sourceOptions.FindIndex(o =>
            string.Equals(o.Mode, _settings.SourceMode, StringComparison.Ordinal)
            && (!string.Equals(o.Mode, "manual", StringComparison.Ordinal)
                || string.Equals(o.Profile, _settings.SourceProfile, StringComparison.Ordinal)));
        SourceCombo.SelectedIndex = index < 0 ? 0 : index;

        _suppressSourceEvents = false;
    }

    private void SyncSourceOptionsIfNeeded()
    {
        if (SourceCombo.IsDropDownOpen) return;

        var sources = TetheringService.GetSourceProfiles();
        if (sources.SequenceEqual(_lastSources, StringComparer.Ordinal)) return;

        _lastSources = sources;
        RefreshSourceOptions();
    }

    private async void SourceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressSourceEvents) return;
        if (SourceCombo.SelectedIndex < 0 || SourceCombo.SelectedIndex >= _sourceOptions.Count) return;

        var option = _sourceOptions[SourceCombo.SelectedIndex];
        var changed = !string.Equals(_settings.SourceMode, option.Mode, StringComparison.Ordinal)
                      || (string.Equals(option.Mode, "manual", StringComparison.Ordinal)
                          && !string.Equals(_settings.SourceProfile, option.Profile, StringComparison.Ordinal));

        _settings.SourceMode = option.Mode;
        _settings.SourceProfile = option.Profile;
        _settings.Save();

        if (!changed) return;

        var local = string.Equals(option.Mode, "off", StringComparison.Ordinal);

        if (!IsHotspotOn)
        {
            // 热点没开：直接记下来源，等下次启动时生效
            ApplySourceSelection(option);
            SetHint(local ? "hint.localSelected" : "hint.sourceSaved");
            return;
        }

        if (_busy) return;
        _busy = true;
        try
        {
            SetHint(local ? "hint.stopping" : "hint.switchingSource");

            // 1. 先用现有管理器关闭系统热点，确保无线射频已释放
            await StopCoreAsync();

            // 2. 热点确实关闭后才切换来源并重建管理器
            ApplySourceSelection(option);
            await Task.Delay(500);

            // 3. 按新模式启动（独立局域网 / 新的共享来源）
            await StartCoreAsync();
        }
        finally
        {
            _busy = false;
            UpdateUi();
        }
    }

    /// <summary>把下拉框的选择写入热点服务：重建管理器，下次启动时生效。</summary>
    private void ApplySourceSelection(SourceOption option)
    {
        _tether.PreferredSource = string.Equals(option.Mode, "manual", StringComparison.Ordinal)
            ? option.Profile
            : null;
        _tether.ResetManager();
    }

    private sealed class SourceOption
    {
        public string Display { get; set; } = "";
        public string Mode { get; set; } = "auto";
        public string Profile { get; set; } = "";
    }

    // ---------- 本地数据目录 ----------

    private static string DataFolderPath =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XHotspot");

    /// <summary>点击「流量用量」卡片：在底部提示条显示流量数据占用空间（不含设置与日志）。</summary>
    private void UsageCard_Tapped(object sender, TappedRoutedEventArgs e)
    {
        // 卡片内的按钮、下拉、日期选择与滚动区域不触发提示，避免误触
        if (IsInteractiveElement(e.OriginalSource as DependencyObject)) return;

        try
        {
            long size = 0;
            foreach (var name in new[] { "traffic.json", "traffic-hourly.json" })
            {
                var file = Path.Combine(DataFolderPath, name);
                if (File.Exists(file)) size += new FileInfo(file).Length;
            }

            SetHint("hint.datasize", TrafficMonitor.FormatBytes(size));
            Diagnostics.Log.Write($"data-size: {size} bytes");
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("data-size: FAILED " + ex.Message);
        }
    }

    private static bool IsInteractiveElement(DependencyObject? element)
    {
        while (element is not null)
        {
            if (element is Microsoft.UI.Xaml.Controls.Primitives.ButtonBase
                || element is Microsoft.UI.Xaml.Controls.Primitives.Selector
                || element is CalendarDatePicker)
                return true;

            element = VisualTreeHelper.GetParent(element);
        }

        return false;
    }

    private void OpenDataFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Directory.CreateDirectory(DataFolderPath);
            Process.Start(new ProcessStartInfo { FileName = DataFolderPath, UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("open-data-folder: " + ex.Message);
        }
    }

    // ---------- 托盘与生命周期 ----------

    /// <summary>托盘右键菜单：首次使用时创建，之后常驻复用，样式跟随主窗口的背景材质与主题。</summary>
    private void ShowTrayMenu(int screenX, int screenY)
    {
        try
        {
            _trayMenu ??= new TrayMenuWindow(ShowFromTray, ToggleFromTray, Quit,
                () => _settings.Backdrop, () => _settings.Theme, () => _isWindowVisible,
                () => { _trayMenu = null; });
            _trayMenu.ShowAt(screenX, screenY, IsHotspotOn);
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("traymenu: show failed " + ex.Message);
        }
    }

    public void ShowFromTray()
    {
        try
        {
            _screenGuard.Disarm("window shown");
            CancelHiddenTrim();
            _quietUntil = DateTime.MinValue;   // 用户回来了，恢复正常回收与刷新节奏
            _idleTicks = 0;

            // 托盘启动或刚从托盘恢复时，桌面底图是按需抓取/重建的
            if (!_backdropApplied)
            {
                _backdropApplied = true;
                if (_desktopBackdrop is null && _settings.UsesWallpaper)
                {
                    try { _desktopBackdrop = DesktopBackdropCapture.Capture(); } catch { }
                }
                ApplyBackdrop();
            }

            _timer.Interval = TimeSpan.FromSeconds(1);
            _appWindow.Show();
            Activate();
            _isWindowVisible = true;
        }
        catch { }
    }

    private void HideToTray()
    {
        _appWindow.Hide();
        _isWindowVisible = false;
        // 隐藏期间降频，但保留 5 秒采样，保证设备事件最多延迟 5 秒
        _timer.Interval = TimeSpan.FromSeconds(5);
        ScheduleHiddenTrim();
    }

    /// <summary>隐藏 30 秒后释放壁纸底图并回收工作集；之后每 5 分钟再回收一次，压住刷新带来的回升。</summary>
    private void ScheduleHiddenTrim()
    {
        CancelHiddenTrim();
        var cts = new CancellationTokenSource();
        _hiddenTrimCts = cts;

        _ = Task.Run(async () =>
        {
            try { await Task.Delay(TimeSpan.FromSeconds(30), cts.Token); }
            catch { return; }

            var first = true;
            while (!cts.IsCancellationRequested)
            {
                var log = first;
                first = false;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (cts.IsCancellationRequested || _isWindowVisible) return;
                    // 熄屏静默期间不做回收：压缩 GC 与界面重绘都会产生活动，可能让刚关掉的屏幕又亮起来
                    if (DateTime.UtcNow < _quietUntil) return;
                    TrimWhileHidden(log);
                });

                try { await Task.Delay(TimeSpan.FromMinutes(5), cts.Token); }
                catch { return; }
            }
        });
    }

    /// <summary>释放壁纸底图，并在后台线程做一次压缩 GC 与工作集回收。</summary>
    private void TrimWhileHidden(bool log)
    {
        try
        {
            WallpaperLayer.Source = null;
            _desktopBackdrop = null;   // 释放抓屏像素缓冲
            _backdropApplied = false;
            // 不动 SystemBackdrop：设置它会重建合成目标，熄屏后重绘会把屏幕重新点亮
        }
        catch (Exception ex)
        {
            if (log) Diagnostics.Log.Write("tray: trim ui failed " + ex.Message);
        }

        // GC 与回收放到后台线程：在界面线程等待终结器可能死锁，尤其系统刚从睡眠恢复时
        _ = Task.Run(() =>
        {
            try
            {
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
                GC.WaitForPendingFinalizers();
                GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);

                using var me = Process.GetCurrentProcess();
                var wsBefore = me.WorkingSet64 / 1048576;
                EmptyWorkingSet(me.Handle);
                me.Refresh();

                if (log)
                {
                    Diagnostics.Log.Write(
                        $"tray: trimmed {wsBefore}MB -> {me.WorkingSet64 / 1048576}MB private={me.PrivateMemorySize64 / 1048576}MB heap={GC.GetTotalMemory(false) / 1048576}MB");
                }
            }
            catch (Exception ex)
            {
                if (log) Diagnostics.Log.Write("tray: trim failed " + ex.Message);
            }
        });
    }

    private void CancelHiddenTrim()
    {
        try
        {
            _hiddenTrimCts?.Cancel();
            _hiddenTrimCts?.Dispose();
        }
        catch { }
        _hiddenTrimCts = null;
    }

    [System.Runtime.InteropServices.DllImport("psapi.dll")]
    private static extern bool EmptyWorkingSet(IntPtr hProcess);

    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    private static extern IntPtr GetCurrentProcess();

    /// <summary>安装/升级时由 --exit 触发：走完整退出流程（停热点、注销托盘），而不是只隐藏窗口。</summary>
    public void RequestExit()
    {
        if (_exiting) return;
        Quit();
    }

    private async void ToggleFromTray()
    {
        if (IsHotspotOn) await StopHotspotAsync();
        else await StartHotspotAsync();
    }

    private async void Quit()
    {
        _exiting = true;
        CancelHiddenTrim();
        _timer.Stop();
        _screenGuard.Dispose();
        SleepBlocker.SetHotspotActive(false);
        _tray?.Dispose();
        _tray = null;

        try { _trayMenu?.Close(); } catch { }
        _trayMenu = null;

        _traffic.Flush();

        await Task.Run(() => _localAp.Stop());
        try { await _tether.StopAsync(); } catch { }
        _tether.ResetManager();

        Close();
        Application.Current.Exit();
    }
}
