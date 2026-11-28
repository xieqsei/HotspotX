using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Windows.Networking.Connectivity;
using Windows.Networking.NetworkOperators;

namespace XHotspot.Services;

public sealed record TetheringResult(bool Success, string Message);

public sealed record TetherClient(string Name, string Mac, string Ip);

/// <summary>
/// 封装 Windows 移动热点（Internet 连接共享）的开启、关闭、配置与设备查询。
/// 使用 WinRT 的 NetworkOperatorTetheringManager，无需管理员权限或第三方驱动。
/// </summary>
public sealed class TetheringService
{
    private NetworkOperatorTetheringManager? _manager;

    public bool IsReady => _manager is not null;

    public bool IsOn => _manager?.TetheringOperationalState == TetheringOperationalState.On;

    public int ClientCount => _manager is null ? 0 : (int)_manager.ClientCount;

    public int MaxClients => _manager is null ? 8 : (int)_manager.MaxClientCount;

    public string SourceName { get; private set; } = "未连接";

    /// <summary>用户指定的上游连接名（为空表示自动选择）。</summary>
    public string? PreferredSource { get; set; }

    /// <summary>当前热点配置使用的频段。</summary>
    public TetheringWiFiBand CurrentBand
    {
        get
        {
            try { return _manager?.GetCurrentAccessPointConfiguration()?.Band ?? TetheringWiFiBand.Auto; }
            catch { return TetheringWiFiBand.Auto; }
        }
    }

    public string Ssid
    {
        get
        {
            try { return _manager?.GetCurrentAccessPointConfiguration()?.Ssid ?? ""; }
            catch { return ""; }
        }
    }

    public string Passphrase
    {
        get
        {
            try { return _manager?.GetCurrentAccessPointConfiguration()?.Passphrase ?? ""; }
            catch { return ""; }
        }
    }

    /// <summary>
    /// 选择一个可用于共享的上游连接。优先使用默认联网连接，
    /// 断网时退而使用任意仍有连通性的连接（例如仅局域网的以太网/无线），
    /// 这样即使上游没网，热点也能继续广播。
    /// </summary>
    private ConnectionProfile? PickProfile()
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(PreferredSource))
            {
                var match = NetworkInformation.GetConnectionProfiles()
                    .FirstOrDefault(p => string.Equals(p.ProfileName, PreferredSource, StringComparison.Ordinal)
                                         && p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None);
                if (match is not null) return match;
            }

            var internet = NetworkInformation.GetInternetConnectionProfile();
            if (internet != null) return internet;

            return NetworkInformation.GetConnectionProfiles()
                .Where(p => p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None)
                .OrderByDescending(p => p.GetNetworkConnectivityLevel())
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    /// <summary>枚举当前可共享的连接名（以太网 / 无线网络等）。</summary>
    public static IReadOnlyList<string> GetSourceProfiles()
    {
        try
        {
            return NetworkInformation.GetConnectionProfiles()
                .Where(p => p.GetNetworkConnectivityLevel() != NetworkConnectivityLevel.None)
                .Select(p => p.ProfileName)
                .Where(n => !string.IsNullOrWhiteSpace(n))
                .Distinct(StringComparer.Ordinal)
                .OrderBy(n => n, StringComparer.CurrentCulture)
                .ToList();
        }
        catch
        {
            return Array.Empty<string>();
        }
    }

    /// <summary>创建（或复用）热点管理器。返回 false 表示当前没有可用上游连接。</summary>
    public bool EnsureManager()
    {
        if (_manager is not null) return true;

        var profile = PickProfile();
        if (profile is null) return false;

        try
        {
            var manager = NetworkOperatorTetheringManager.CreateFromConnectionProfile(profile);
            _manager = manager;
            SourceName = string.IsNullOrWhiteSpace(profile.ProfileName) ? "本地连接" : profile.ProfileName;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>丢弃当前管理器，下次 EnsureManager 会用最新连接重建（上游切换时使用）。</summary>
    public void ResetManager() => _manager = null;

    public async Task<TetheringResult> StartAsync()
    {
        if (!EnsureManager())
            return new TetheringResult(false, "tether.noSource");

        try
        {
            var result = await _manager!.StartTetheringAsync();
            return result.Status == TetheringOperationStatus.Success
                ? new TetheringResult(true, "tether.ok")
                : new TetheringResult(false, Describe(result.Status));
        }
        catch (Exception ex)
        {
            return new TetheringResult(false, ex.Message);
        }
    }

    public async Task<TetheringResult> StopAsync()
    {
        if (_manager is null && !EnsureManager())
            return new TetheringResult(true, "tether.off");

        try
        {
            var result = await _manager!.StopTetheringAsync();
            return result.Status == TetheringOperationStatus.Success
                ? new TetheringResult(true, "tether.off")
                : new TetheringResult(false, Describe(result.Status));
        }
        catch (Exception ex)
        {
            return new TetheringResult(false, ex.Message);
        }
    }

    /// <summary>修改 SSID / 密码 / 频段。热点开启状态下 Windows 会即时应用。</summary>
    public async Task<TetheringResult> ApplyConfigAsync(string ssid, string passphrase, TetheringWiFiBand band = TetheringWiFiBand.Auto)
    {
        if (!EnsureManager())
            return new TetheringResult(false, "tether.noSource");

        try
        {
            var config = _manager!.GetCurrentAccessPointConfiguration();
            config.Ssid = ssid;
            config.Passphrase = passphrase;
            config.Band = band;

            await _manager.ConfigureAccessPointAsync(config);

            var applied = _manager.GetCurrentAccessPointConfiguration();
            return string.Equals(applied.Ssid, ssid, StringComparison.Ordinal)
                ? new TetheringResult(true, "tether.applied")
                : new TetheringResult(false, "tether.notApplied");
        }
        catch (Exception ex)
        {
            return new TetheringResult(false, ex.Message);
        }
    }

    public Task<IReadOnlyList<TetherClient>> GetClientsAsync()
    {
        if (_manager is null) return Task.FromResult<IReadOnlyList<TetherClient>>(Array.Empty<TetherClient>());

        try
        {
            var clients = _manager.GetTetheringClients()
                .Select(c =>
                {
                    var hosts = c.HostNames
                        .Select(h => h.DisplayName)
                        .Where(n => !string.IsNullOrWhiteSpace(n))
                        .ToList();

                    var ip = hosts.FirstOrDefault(IsIPv4) ?? "";
                    var name = hosts.FirstOrDefault(h => !IsIPv4(h)) ?? (ip.Length > 0 ? ip : "未知设备");

                    return new TetherClient(name, c.MacAddress, ip);
                })
                .ToList();

            return Task.FromResult<IReadOnlyList<TetherClient>>(clients);
        }
        catch
        {
            return Task.FromResult<IReadOnlyList<TetherClient>>(Array.Empty<TetherClient>());
        }
    }

    private static bool IsIPv4(string value)
        => IPAddress.TryParse(value, out var address) && address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork;

    private static string Describe(TetheringOperationStatus status) => status switch
    {
        TetheringOperationStatus.Success => "tether.ok",
        TetheringOperationStatus.OperationInProgress => "tether.inProgress",
        TetheringOperationStatus.WiFiDeviceOff => "tether.wifiOff",
        TetheringOperationStatus.MobileBroadbandDeviceOff => "tether.bbOff",
        TetheringOperationStatus.NetworkLimitedConnectivity => "tether.limited",
        TetheringOperationStatus.EntitlementCheckTimeout => "tether.unknown",
        TetheringOperationStatus.EntitlementCheckFailure => "tether.unknown",
        TetheringOperationStatus.BluetoothDeviceOff => "tether.unknown",
        TetheringOperationStatus.Unknown => "tether.unknown",
        _ => "tether.unknown"
    };
}
