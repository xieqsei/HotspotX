using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using XHotspot.Services;

namespace XHotspot;

public partial class App : Application
{
    private const string MutexName = "XHotspot.SingleInstance";
    private const string ShowEventName = "XHotspot.ShowWindow";
    private const string ExitEventName = "XHotspot.ExitApp";

    private static Mutex? _mutex;
    private static EventWaitHandle? _showEvent;
    private static EventWaitHandle? _exitEvent;

    public static MainWindow? MainWindow { get; private set; }

    public App()
    {
        InitializeComponent();
        UnhandledException += (_, e) =>
        {
            Diagnostics.Log.Write("Unhandled(Xaml): " + e.Exception);
            e.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Diagnostics.Log.Write("Unhandled(AppDomain): " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) =>
        {
            Diagnostics.Log.Write("UnobservedTask: " + e.Exception);
            e.SetObserved();
        };
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Diagnostics.Log.Write("app: launched " + string.Join(" ", Environment.GetCommandLineArgs().Skip(1)));
        var cmdArgs = Environment.GetCommandLineArgs();
        var startHidden = cmdArgs.Any(a => a.Equals("--tray", StringComparison.OrdinalIgnoreCase));
        // 安装程序用 --exit 请求已有实例正常退出（走完整清理流程，避免强制结束留下卡死进程）
        var exitRequested = cmdArgs.Any(a => a.Equals("--exit", StringComparison.OrdinalIgnoreCase));
        // 由 HKCU\...\Run 拉起（开机自启），启动时要弹常驻通知，无论是否静默
        var autoStarted = cmdArgs.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase));

        _mutex = new Mutex(initiallyOwned: true, MutexName, out var isFirstInstance);
        if (!isFirstInstance)
        {
            // 已有实例在运行：按参数通知它显示窗口或退出，然后本进程立即结束
            try
            {
                using var signal = EventWaitHandle.OpenExisting(exitRequested ? ExitEventName : ShowEventName);
                signal.Set();
            }
            catch { }

            Exit();
            return;
        }

        // 没有其他实例在运行，--exit 只作为“确保已退出”的空操作
        if (exitRequested)
        {
            Exit();
            return;
        }

        try
        {
            _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
            ThreadPool.RegisterWaitForSingleObject(
                _showEvent,
                (_, _) => MainWindow?.DispatcherQueue.TryEnqueue(() => MainWindow?.ShowFromTray()),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);

            _exitEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ExitEventName);
            ThreadPool.RegisterWaitForSingleObject(
                _exitEvent,
                (_, _) => MainWindow?.DispatcherQueue.TryEnqueue(() => MainWindow?.RequestExit()),
                null,
                Timeout.Infinite,
                executeOnlyOnce: false);
        }
        catch { }

        // 必须在窗口出现前抓取桌面，否则会拍到自己的窗口；托盘启动时按需再抓，避免常驻占用。
        // 亚克力 / 纯色模式不使用壁纸底图，跳过抓取可省下一次全屏缓冲（约 15 MB 临时内存）
        DesktopBackdropCapture.Result? backdrop = null;
        if (!startHidden && AppSettings.Load().UsesWallpaper)
        {
            try { backdrop = DesktopBackdropCapture.Capture(); }
            catch { }
        }

        MainWindow = new MainWindow(startHidden, backdrop, autoStarted);
        Diagnostics.Log.Write("app: window created");
    }
}
