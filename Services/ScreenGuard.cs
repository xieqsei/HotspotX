using System;
using System.Runtime.InteropServices;

namespace XHotspot.Services;

/// <summary>
/// 熄屏守护：只在用户点击「立即熄屏」后启用，系统自身空闲熄屏不启用。
/// 部分 2.4G 键鼠会周期性发送空的 HID 报告维持链路（实测某键盘每 30 秒一条 03 00 00），
/// Windows 把它当作一次用户输入，于是刚关掉的屏幕会被重新点亮。
/// 这里监听显示器状态：被点亮时回看这段时间有没有真实的按键或鼠标动作（Raw Input 判定），
/// 没有就重新关屏；一旦检测到真实输入，立即解除守护，把屏幕交还给用户。
/// </summary>
internal sealed class ScreenGuard : IDisposable
{
    private const uint WmInput = 0x00FF;
    private const uint WmPowerBroadcast = 0x0218;
    private const uint PbtPowerSettingChange = 0x8013;

    private const uint RidInput = 0x10000003;
    private const uint RidEvInputSink = 0x00000100;
    private const uint RidEvRemove = 0x00000001;
    private const uint RimTypeMouse = 0;
    private const uint RimTypeKeyboard = 1;
    private const uint HeaderSizeX64 = 24;

    /// <summary>关屏后这段时间内的显示状态事件一律忽略，防止被 SC_MONITORPOWER 自身的状态抖动反复触发。</summary>
    private const int IgnoreAfterOffMs = 1200;

    /// <summary>判定「这次点亮来自真实操作」的回看窗口。</summary>
    private const int RealInputWindowMs = 1200;

    /// <summary>两次重新关屏之间的最小间隔。</summary>
    private const int RepostIntervalMs = 1500;

    /// <summary>连续重关次数上限；异常情况下放弃守护，避免无限对抗。</summary>
    private const int MaxReposts = 200;

    [StructLayout(LayoutKind.Sequential)]
    private struct RawInputDevice
    {
        public ushort UsagePage;
        public ushort Usage;
        public uint Flags;
        public IntPtr Target;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PowerBroadcastSetting
    {
        public Guid PowerSetting;
        public uint DataLength;
        public byte Data;
    }

    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool RegisterRawInputDevices(RawInputDevice[] devices, uint count, uint size);

    [DllImport("user32.dll")]
    private static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern IntPtr RegisterPowerSettingNotification(IntPtr hwnd, ref Guid guid, uint flags);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool UnregisterPowerSettingNotification(IntPtr registration);

    private IntPtr _hwnd;
    private IntPtr _notification;
    private bool _baseline;
    private bool _armed;
    private bool _rawRegistered;
    private long _lastRealInput;
    private long _lastOffPost;
    private long _ignoreUntil;
    private int _reposts;

    public bool Armed => _armed;

    /// <summary>绑定窗口句柄并注册显示器状态通知；重复调用无副作用。</summary>
    public void Attach(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || hwnd == _hwnd) return;
        _hwnd = hwnd;

        if (_notification != IntPtr.Zero) return;

        try
        {
            var guid = ConsoleDisplayState;
            _notification = RegisterPowerSettingNotification(hwnd, ref guid, 0);
            Diagnostics.Log.Write("guard: display-notify=" + (_notification != IntPtr.Zero));
        }
        catch
        {
            Diagnostics.Log.Write("guard: display-notify failed");
        }
    }

    /// <summary>开始守护。调用方应已投递关屏消息。</summary>
    public void Arm()
    {
        if (_hwnd == IntPtr.Zero) return;

        _armed = true;
        _reposts = 0;
        _lastRealInput = Environment.TickCount64;
        _ignoreUntil = Environment.TickCount64 + IgnoreAfterOffMs;
        SetRawInput(true);
        Diagnostics.Log.Write("guard: armed");
    }

    /// <summary>解除守护；不受真实输入影响时也应在显示窗口、退出程序等场景调用。</summary>
    public void Disarm(string reason)
    {
        var wasArmed = _armed;
        _armed = false;
        _reposts = 0;
        SetRawInput(false);

        if (wasArmed) Diagnostics.Log.Write("guard: released (" + reason + ")");
    }

    /// <summary>在窗口过程中调用，转发 WM_INPUT 与显示器状态变更。</summary>
    public void HandleMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmInput)
        {
            if (_armed) HandleRawInput(lParam);
        }
        else if (msg == WmPowerBroadcast && (uint)wParam.ToInt64() == PbtPowerSettingChange)
        {
            HandlePowerBroadcast(lParam);
        }
    }

    private void SetRawInput(bool enabled)
    {
        if (_hwnd == IntPtr.Zero || enabled == _rawRegistered) return;

        var devices = new[]
        {
            new RawInputDevice
            {
                UsagePage = 0x01,
                Usage = 0x06,
                Flags = enabled ? RidEvInputSink : RidEvRemove,
                Target = enabled ? _hwnd : IntPtr.Zero
            },
            new RawInputDevice
            {
                UsagePage = 0x01,
                Usage = 0x02,
                Flags = enabled ? RidEvInputSink : RidEvRemove,
                Target = enabled ? _hwnd : IntPtr.Zero
            }
        };

        try
        {
            var ok = RegisterRawInputDevices(devices, (uint)devices.Length, (uint)Marshal.SizeOf<RawInputDevice>());
            _rawRegistered = enabled && ok;
        }
        catch
        {
            _rawRegistered = false;
        }
    }

    /// <summary>
    /// 只认「真实输入」：按键报告里键码/扫描码非 0，鼠标报告里有按键或位移。
    /// 键鼠的链路保活空报告（全 0）会被忽略，多媒体键集合本来就未注册，不会走到这里。
    /// </summary>
    private void HandleRawInput(IntPtr lParam)
    {
        try
        {
            uint size = 0;
            GetRawInputData(lParam, RidInput, IntPtr.Zero, ref size, HeaderSizeX64);
            if (size <= HeaderSizeX64) return;

            var buffer = Marshal.AllocHGlobal((int)size);
            try
            {
                var length = size;
                if (GetRawInputData(lParam, RidInput, buffer, ref length, HeaderSizeX64) != size) return;

                var type = (uint)Marshal.ReadInt32(buffer, 0);
                var data = IntPtr.Add(buffer, (int)HeaderSizeX64);
                var real = false;

                if (type == RimTypeMouse)
                {
                    var buttons = (uint)Marshal.ReadInt32(data, 4);
                    var dx = Marshal.ReadInt32(data, 12);
                    var dy = Marshal.ReadInt32(data, 16);
                    real = (buttons & 0x7FFF) != 0 || dx != 0 || dy != 0;
                }
                else if (type == RimTypeKeyboard)
                {
                    var makeCode = (ushort)Marshal.ReadInt16(data, 0);
                    var vkey = (ushort)Marshal.ReadInt16(data, 6);
                    real = makeCode != 0 || vkey != 0;
                }

                if (!real) return;

                _lastRealInput = Environment.TickCount64;
                Disarm("user input");
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
        catch { }
    }

    private void HandlePowerBroadcast(IntPtr lParam)
    {
        try
        {
            var setting = Marshal.PtrToStructure<PowerBroadcastSetting>(lParam);
            if (setting.PowerSetting != ConsoleDisplayState) return;

            // 注册后收到的第一条只是「当前状态」，只作为基线
            if (!_baseline)
            {
                _baseline = true;
                return;
            }

            if (setting.Data != 1 || !_armed) return;   // 只处理「点亮」

            var now = Environment.TickCount64;
            if (now < _ignoreUntil) return;

            if (now - _lastRealInput < RealInputWindowMs)
            {
                Disarm("user input");
                return;
            }

            if (now - _lastOffPost < RepostIntervalMs) return;
            if (_reposts >= MaxReposts)
            {
                Disarm("repost limit");
                return;
            }

            _reposts++;
            _lastOffPost = now;
            _ignoreUntil = now + IgnoreAfterOffMs;
            SleepBlocker.TurnOffScreen();
            Diagnostics.Log.Write("guard: wake without input, re-off #" + _reposts);
        }
        catch { }
    }

    public void Dispose()
    {
        Disarm("dispose");

        if (_notification != IntPtr.Zero)
        {
            try { UnregisterPowerSettingNotification(_notification); } catch { }
            _notification = IntPtr.Zero;
        }
    }
}
