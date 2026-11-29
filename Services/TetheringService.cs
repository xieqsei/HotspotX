using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Threading;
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

    // 设备查询会调用系统 COM（GetTetheringClients），热点刚关闭或服务异常时可能长时间不返回，
    // 因此放到后台线程并加超时，避免把界面线程一起挂住。
    private int _clientsInFlight;
    private IReadOnlyList<TetherClient> _lastClients = Array.Empty<TetherClient>();

    // 热点状态与配置一律走缓存：这些 COM 读取在系统共享服务异常时会永久阻塞，
    // 放在界面线程上会直接卡死窗口（实测发生过）。后台刷新带 3 秒超时。
    private int _stateInFlight;
    private bool _cachedIsOn;
    private int _cachedClientCount;
    private int _cachedMaxClients = 8;
    private string _cachedSsid = "";
    private string _cachedPassphrase = "";
    private TetheringWiFiBand _cachedBand = TetheringWiFiBand.Auto;

    public bool IsReady => _manager is not null;

    /// <summary>给界面用的缓存值，不做 COM 读取。</summary>
    public bool IsOn => _cachedIsOn;

    public int ClientCount => _cachedClientCount;

    public int MaxClients => _cachedMaxClients;

    public string SourceName { get; private set; } = "未连接";

    /// <summary>用户指定的上游连接名（为空表示自动选择）。</summary>
    public string? PreferredSource { get; set; }

    /// <summary>当前热点配置使用的频段（缓存）。</summary>
    public TetheringWiFiBand CurrentBand => _cachedBand;

    public string Ssid => _cachedSsid;

    public string Passphrase => _cachedPassphrase;

    /// <summary>
    /// 在后台刷新热点状态与配置（最多等 3 秒）。系统共享服务无响应时保持上次的值，不阻塞界面。
    /// </summary>
    public async Task RefreshStateAsync()
    {
        var manager = _manager;
        if (manager is null) return;
        if (Interlocked.CompareExchange(ref _stateInFlight, 1, 0) != 0) return;

        var task = Task.Run(() =>
        {
            try
            {
                var on = manager.TetheringOperationalState == TetheringOperationalState.On;
                var count = (int)manager.ClientCount;
                var max = (int)manager.MaxClientCount;
                var config = manager.GetCurrentAccessPointConfiguration();
                return (on, count, max, config?.Ssid ?? "", config?.Passphrase ?? "",
                    config?.Band ?? TetheringWiFiBand.Auto);
            }
            finally
            {
                Interlocked.Exchange(ref _stateInFlight, 0);
            }
        });

        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(3))) != task)
        {
            if (!_stateTimeoutLogged)
            {
                _stateTimeoutLogged = true;
                Diagnostics.Log.Write("tether: 状态查询超过 3 秒未返回，系统共享服务可能在恢复中，本次沿用上次状态");
            }
            return;
        }

        try
        {
            var (on, count, max, ssid, pass, band) = await task;
            _cachedIsOn = on;
            _cachedClientCount = count;
            if (max > 0) _cachedMaxClients = max;
            if (!string.IsNullOrWhiteSpace(ssid)) _cachedSsid = ssid;
            if (!string.IsNullOrWhiteSpace(pass)) _cachedPassphrase = pass;
            _cachedBand = band;
            _stateTimeoutLogged = false;
        }
        catch (Exception ex)
        {
            if (!_stateTimeoutLogged)
            {
                _stateTimeoutLogged = true;
                Diagnostics.Log.Write("tether: 状态查询失败 " + ex.Message);
            }
        }
    }

    private bool _stateTimeoutLogged;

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
            if (result.Status == TetheringOperationStatus.Success)
            {
                _cachedIsOn = true;
                return new TetheringResult(true, "tether.ok");
            }

            return new TetheringResult(false, Describe(result.Status));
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
            if (result.Status == TetheringOperationStatus.Success)
            {
                _cachedIsOn = false;
                _cachedClientCount = 0;
                return new TetheringResult(true, "tether.off");
            }

            return new TetheringResult(false, Describe(result.Status));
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
            var config = new NetworkOperatorTetheringAccessPointConfiguration
            {
                Ssid = ssid,
                Passphrase = passphrase,
                Band = band
            };

            await _manager!.ConfigureAccessPointAsync(config);

            // 不再回读配置：读取本身也是 COM 调用，系统服务异常时会卡住界面
            _cachedSsid = ssid;
            _cachedPassphrase = passphrase;
            _cachedBand = band;
            return new TetheringResult(true, "tether.applied");
        }
        catch (Exception ex)
        {
            return new TetheringResult(false, ex.Message);
        }
    }

    public async Task<IReadOnlyList<TetherClient>> GetClientsAsync()
    {
        var manager = _manager;
        if (manager is null) return Array.Empty<TetherClient>();

        // 上一次调用还卡在系统里时不再叠加新调用，避免线程堆积
        if (Interlocked.CompareExchange(ref _clientsInFlight, 1, 0) != 0) return _lastClients;

        var task = Task.Run(() =>
        {
            try
            {
                return ReadClients(manager);
            }
            finally
            {
                Interlocked.Exchange(ref _clientsInFlight, 0);
            }
        });

        var finished = await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(3)));
        if (finished != task)
        {
            Diagnostics.Log.Write("tether: GetTetheringClients 超过 3 秒未返回，本次沿用上次的设备列表");
            return _lastClients;
        }

        try
        {
            _lastClients = await task;
        }
        catch (Exception ex)
        {
            // 少数环境下该 COM 对象只在创建它的线程可用：退回原线程调用一次
            Diagnostics.Log.Write("tether: 后台读取设备失败，改用界面线程：" + ex.Message);
            try { _lastClients = ReadClients(manager); } catch { }
        }

        return _lastClients;
    }

    private static IReadOnlyList<TetherClient> ReadClients(NetworkOperatorTetheringManager manager)
    {
        var clients = manager.GetTetheringClients()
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

        return clients;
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
