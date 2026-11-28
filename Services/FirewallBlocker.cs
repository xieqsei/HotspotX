using System;
using System.Diagnostics;
using System.Threading.Tasks;

namespace XHotspot.Services;

/// <summary>
/// 用 Windows 防火墙按 IP 拦截/放行设备。需要管理员权限，首次操作会弹出 UAC。
/// 规则名固定为 XHotspot-Block-&lt;IP&gt;，便于幂等添加与删除。
/// </summary>
public static class FirewallBlocker
{
    public static Task<bool> SetAsync(string ip, bool block) => Task.Run(() => Set(ip, block));

    private static bool Set(string ip, bool block)
    {
        if (string.IsNullOrWhiteSpace(ip)) return false;

        var name = "XHotspot-Block-" + ip;
        if (!block)
            return RunNetsh($"advfirewall firewall delete rule name={name}");

        // 出站拦截挡住设备访问外网，入站拦截挡住设备访问本机服务
        var outbound = RunNetsh(
            $"advfirewall firewall add rule name={name} dir=out action=block remoteip={ip} enable=yes profile=any");
        var inbound = RunNetsh(
            $"advfirewall firewall add rule name={name} dir=in action=block remoteip={ip} enable=yes profile=any");
        return outbound || inbound;
    }

    private static bool RunNetsh(string arguments)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -WindowStyle Hidden -Command \"netsh {arguments}\"",
                UseShellExecute = true,
                Verb = "runas",
                WindowStyle = ProcessWindowStyle.Hidden,
                CreateNoWindow = true
            };

            using var process = Process.Start(psi);
            if (process is null) return false;
            if (!process.WaitForExit(30000)) return false;
            return process.ExitCode == 0;
        }
        catch
        {
            // 用户取消 UAC 或系统拒绝执行
            return false;
        }
    }
}
