using System;
using System.Runtime.InteropServices;

namespace XHotspot.Services;

/// <summary>
/// 热点开启期间阻止系统进入睡眠。只阻止"休眠/睡眠"，不阻止屏幕自动关闭。
/// SetThreadExecutionState 的持续状态属于调用线程，因此必须在 UI 线程调用。
/// </summary>
internal static class SleepBlocker
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint WmSysCommand = 0x0112;
    private const int ScMonitorPower = 0xF170;
    private const int MonitorOff = 2;

    private static bool _active;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint SetThreadExecutionState(uint flags);

    /// <summary>
    /// 用 PostMessage 而不是 SendMessage：SendMessage 广播到所有顶层窗口时会同步等待
    /// 每个窗口处理完，只要有一个窗口阻塞，UI 线程就会一起卡死（熄屏后界面未响应的原因）。
    /// PostMessage 投递后立即返回，不阻塞 UI 线程。
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    /// <summary>立即关闭显示器；程序、热点和后台任务不受影响。</summary>
    public static void TurnOffScreen()
    {
        PostMessage(new IntPtr(0xFFFF), WmSysCommand, (IntPtr)ScMonitorPower, (IntPtr)MonitorOff);
    }

    /// <summary>热点开/关变化时调用；重复调用同一状态不会重复设置。</summary>
    public static void SetHotspotActive(bool active)
    {
        if (active == _active) return;
        _active = active;

        SetThreadExecutionState(active ? EsContinuous | EsSystemRequired : EsContinuous);
        Diagnostics.Log.Write("sleep-block: " + (active ? "on" : "off"));
    }
}
