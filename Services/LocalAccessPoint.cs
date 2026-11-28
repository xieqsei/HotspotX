using System;
using System.Threading.Tasks;
using Windows.Devices.WiFiDirect;
using Windows.Security.Credentials;

namespace XHotspot.Services;

/// <summary>
/// 「关闭网络」模式下使用 Wi-Fi Direct 独立广播一个热点：不共享任何上游网络，
/// 连接的设备只能在同一局域网内互相访问，无法上网。
/// </summary>
public sealed class LocalAccessPoint
{
    private WiFiDirectAdvertisementPublisher? _publisher;

    public bool IsOn
    {
        get
        {
            try { return _publisher?.Status == WiFiDirectAdvertisementPublisherStatus.Started; }
            catch { return false; }
        }
    }

    public async Task<TetheringResult> StartAsync(string ssid, string passphrase)
    {
        Stop();

        WiFiDirectAdvertisementPublisher publisher;
        try
        {
            publisher = new WiFiDirectAdvertisementPublisher();
            publisher.Advertisement.IsAutonomousGroupOwnerEnabled = true;

            var legacy = publisher.Advertisement.LegacySettings;
            if (legacy is null)
                return new TetheringResult(false, "tether.localNotSupported");

            legacy.IsEnabled = true;
            legacy.Ssid = ssid;
            legacy.Passphrase = new PasswordCredential
            {
                UserName = ssid,
                Password = passphrase
            };

            publisher.StatusChanged += OnStatusChanged;
            _publisher = publisher;

            Diagnostics.Log.Write("localap: start begin");
            publisher.Start();
            Diagnostics.Log.Write("localap: start returned");
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("localap: start failed " + ex.Message);
            Stop();
            return new TetheringResult(false, "tether.localStartFailed|" + ex.Message);
        }

        // Start() 是异步生效的：等状态落定，Aborted 视为失败，交给上层重试
        for (var i = 0; i < 15; i++)
        {
            var status = publisher.Status;
            if (status == WiFiDirectAdvertisementPublisherStatus.Started)
                return new TetheringResult(true, "tether.localStarted");
            if (status == WiFiDirectAdvertisementPublisherStatus.Aborted)
                break;
            await Task.Delay(100);
        }

        var final = publisher.Status;
        Diagnostics.Log.Write("localap: not started, status=" + final);
        Stop();
        return new TetheringResult(false, final == WiFiDirectAdvertisementPublisherStatus.Aborted
            ? "tether.localNotReady"
            : "tether.localTimeout");
    }

    public void Stop()
    {
        var publisher = _publisher;
        _publisher = null;
        if (publisher is null) return;

        try
        {
            publisher.StatusChanged -= OnStatusChanged;
            publisher.Stop();
        }
        catch (Exception ex)
        {
            Diagnostics.Log.Write("localap: stop failed " + ex.Message);
        }
    }

    private static void OnStatusChanged(WiFiDirectAdvertisementPublisher sender, WiFiDirectAdvertisementPublisherStatusChangedEventArgs args)
        => Diagnostics.Log.Write($"localap: status={args.Status} error={args.Error}");
}
