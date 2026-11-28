using Microsoft.Windows.AppNotifications;
using Microsoft.Windows.AppNotifications.Builder;

namespace XHotspot.Services;

/// <summary>
/// 系统通知（Windows 通知中心）。与托盘气泡不同，通知会常驻通知中心，
/// 直到用户在通知中心里手动清除。
/// </summary>
internal static class AppNotifications
{
    private const string StartupTag = "startup";
    private const string StartupGroup = "startup";

    private static bool _registered;

    private static bool EnsureRegistered()
    {
        if (_registered) return true;

        try
        {
            AppNotificationManager.Default.Register();
            _registered = true;
            return true;
        }
        catch (System.Exception ex)
        {
            Diagnostics.Log.Write("toast: register failed " + ex.Message);
            return false;
        }
    }

    /// <summary>弹出常驻通知；返回 false 时调用方应回退到托盘气泡。</summary>
    /// <remarks>
    /// 固定 Tag + Group：再次弹出时 Windows 会用新通知替换通知中心里的旧通知，
    /// 而不是不断累积。用户手动清除后，下次启动会重新出现一条。
    /// </remarks>
    public static bool TryShow(string title, string body)
    {
        try
        {
            if (!EnsureRegistered()) return false;

            var notification = new AppNotificationBuilder()
                .AddText(title)
                .AddText(body)
                .BuildNotification();

            notification.Tag = StartupTag;
            notification.Group = StartupGroup;

            AppNotificationManager.Default.Show(notification);
            return true;
        }
        catch (System.Exception ex)
        {
            Diagnostics.Log.Write("toast: show failed " + ex.Message);
            return false;
        }
    }
}
