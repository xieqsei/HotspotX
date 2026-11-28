using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Net.NetworkInformation;

namespace XHotspot.Services;

/// <summary>
/// 通过热点虚拟网卡（Microsoft Wi-Fi Direct Virtual Adapter）的字节计数器统计实时速率与累计用量，
/// 同时维护近 60 秒曲线与按天持久化的历史用量。
/// </summary>
public sealed class TrafficMonitor
{
    private const int HistoryLength = 60;

    private readonly TrafficStore _store = new();
    private readonly Stopwatch _rateWatch = Stopwatch.StartNew();
    private readonly List<double> _downHistory = new();
    private readonly List<double> _upHistory = new();

    private long _baseRx;
    private long _baseTx;
    private long _lastRx;
    private long _lastTx;
    private double _peakMbps;
    private bool _hasBaseline;

    public double DownMbps { get; private set; }
    public double UpMbps { get; private set; }
    public double RateMbps => DownMbps + UpMbps;

    public double PeakMbps => _peakMbps;

    public long SessionDownBytes { get; private set; }
    public long SessionUpBytes { get; private set; }
    public long TotalBytes => SessionDownBytes + SessionUpBytes;
    public long UploadBytes => SessionUpBytes;

    public IReadOnlyList<double> DownHistory => _downHistory;
    public IReadOnlyList<double> UpHistory => _upHistory;

    public long TodayRx => _store.GetDay(DateTime.Now.ToString("yyyy-MM-dd")).Rx;
    public long TodayTx => _store.GetDay(DateTime.Now.ToString("yyyy-MM-dd")).Tx;

    /// <summary>按天查询历史用量，日期格式 yyyy-MM-dd。</summary>
    public (long Rx, long Tx) GetDay(string date) => _store.GetDay(date);

    /// <summary>按小时查询历史用量。</summary>
    public (long Rx, long Tx) GetHour(string date, int hour) => _store.GetHour(date, hour);

    public void Reset()
    {
        _hasBaseline = false;
        SessionDownBytes = SessionUpBytes = 0;
        _lastRx = _lastTx = 0;
        DownMbps = UpMbps = 0;
        _peakMbps = 0;
        _downHistory.Clear();
        _upHistory.Clear();
        _rateWatch.Restart();
    }

    public void Flush() => _store.Save();

    /// <summary>每秒调用一次；热点关闭时速率归零，曲线继续滚动。</summary>
    public void Sample(bool hotspotOn)
    {
        if (!hotspotOn)
        {
            DownMbps = UpMbps = 0;
            PushHistory(0, 0);
            return;
        }

        var nic = FindHotspotAdapter();
        if (nic is null)
        {
            DownMbps = UpMbps = 0;
            PushHistory(0, 0);
            return;
        }

        var (rx, tx) = ReadCounters(nic);

        if (!_hasBaseline)
        {
            _baseRx = rx;
            _baseTx = tx;
            _lastRx = rx;
            _lastTx = tx;
            _hasBaseline = true;
            _rateWatch.Restart();
            DownMbps = UpMbps = 0;
            PushHistory(0, 0);
            return;
        }

        // 网卡重建导致计数器回退时，重建基线
        if (rx < _baseRx || tx < _baseTx)
        {
            _hasBaseline = false;
            return;
        }

        // 热点视角：网卡「发出」的字节 = 客户端下载，「收到」的字节 = 客户端上传
        SessionDownBytes = tx - _baseTx;
        SessionUpBytes = rx - _baseRx;

        var seconds = _rateWatch.Elapsed.TotalSeconds;
        if (seconds < 0.5) return;

        var deltaDown = Math.Max(0, tx - _lastTx);
        var deltaUp = Math.Max(0, rx - _lastRx);

        DownMbps = deltaDown * 8.0 / seconds / 1_000_000.0;
        UpMbps = deltaUp * 8.0 / seconds / 1_000_000.0;
        if (RateMbps > _peakMbps) _peakMbps = RateMbps;

        _lastRx = rx;
        _lastTx = tx;
        _rateWatch.Restart();

        PushHistory(DownMbps, UpMbps);
        _store.Add(deltaDown, deltaUp);
    }

    private void PushHistory(double down, double up)
    {
        _downHistory.Add(down);
        _upHistory.Add(up);
        while (_downHistory.Count > HistoryLength) _downHistory.RemoveAt(0);
        while (_upHistory.Count > HistoryLength) _upHistory.RemoveAt(0);
    }

    private static NetworkInterface? FindHotspotAdapter()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up)
                .Where(n => n.Description.Contains("Wi-Fi Direct", StringComparison.OrdinalIgnoreCase)
                            || n.Description.Contains("Hosted Network", StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(SafeTotal)
                .FirstOrDefault();
        }
        catch
        {
            return null;
        }
    }

    private static long SafeTotal(NetworkInterface nic)
    {
        var (rx, tx) = ReadCounters(nic);
        return rx + tx;
    }

    private static (long rx, long tx) ReadCounters(NetworkInterface nic)
    {
        try
        {
            // 取 IPv4 + IPv6 合计，热点客户端常用 IPv6，只统计 v4 会少算
            var ip = nic.GetIPStatistics();
            return (ip.BytesReceived, ip.BytesSent);
        }
        catch
        {
            try
            {
                var v4 = nic.GetIPv4Statistics();
                return (v4.BytesReceived, v4.BytesSent);
            }
            catch
            {
                return (0, 0);
            }
        }
    }

    public static string FormatRate(double mbps)
        => mbps >= 100 ? $"{mbps:0} Mbps" : $"{mbps:0.0} Mbps";

    public static string FormatBytes(long bytes)
    {
        const double kb = 1024;
        const double mb = kb * 1024;
        const double gb = mb * 1024;
        const double tb = gb * 1024;

        if (bytes >= tb) return $"{bytes / tb:0.00} TB";
        if (bytes >= gb) return $"{bytes / gb:0.00} GB";
        if (bytes >= mb) return $"{bytes / mb:0.0} MB";
        if (bytes >= kb) return $"{bytes / kb:0} KB";
        return $"{bytes} B";
    }
}
