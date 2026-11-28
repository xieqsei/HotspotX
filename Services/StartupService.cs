using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace XHotspot.Services;

/// <summary>通过 HKCU\...\Run 实现开机自启，无需管理员权限。</summary>
public static class StartupService
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "XHotspot";

    private static string Command(bool silent)
    {
        var exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule?.FileName ?? "";
        // --autostart 用于区分“随系统启动”和用户手动双击启动，前者启动时要弹常驻通知
        return silent ? $"\"{exe}\" --autostart --tray" : $"\"{exe}\" --autostart";
    }

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: false);
            return key?.GetValue(ValueName) is string value && value.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    public static bool SetEnabled(bool enabled, bool silent)
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                            ?? Registry.CurrentUser.CreateSubKey(RunKey);
            if (key is null) return false;

            if (enabled) key.SetValue(ValueName, Command(silent));
            else key.DeleteValue(ValueName, throwOnMissingValue: false);

            return true;
        }
        catch
        {
            return false;
        }
    }
}
