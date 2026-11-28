using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace XHotspot.Services;

/// <summary>按天（以及当天的按小时）累计的流量记录，用于流量统计图表。</summary>
public sealed class TrafficStore
{
    public sealed class DayEntry
    {
        public string Date { get; set; } = "";
        public long Rx { get; set; }
        public long Tx { get; set; }
    }

    public sealed class HourEntry
    {
        public string Date { get; set; } = "";
        public long[] Rx { get; set; } = new long[24];
        public long[] Tx { get; set; } = new long[24];
    }

    private readonly List<DayEntry> _days = new();
    private readonly List<HourEntry> _hours = new();
    private int _pending;

    private static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XHotspot");

    private static string FilePath => Path.Combine(Folder, "traffic.json");
    private static string HourPath => Path.Combine(Folder, "traffic-hourly.json");

    public TrafficStore()
    {
        Load();
    }

    /// <summary>按天查询用量，日期格式 yyyy-MM-dd。</summary>
    public (long Rx, long Tx) GetDay(string date)
    {
        var entry = _days.FirstOrDefault(d => d.Date == date);
        return entry is null ? (0, 0) : (entry.Rx, entry.Tx);
    }

    /// <summary>按小时查询用量。</summary>
    public (long Rx, long Tx) GetHour(string date, int hour)
    {
        if (hour is < 0 or > 23) return (0, 0);

        var entry = _hours.FirstOrDefault(h => h.Date == date);
        if (entry is null || entry.Rx.Length < 24 || entry.Tx.Length < 24) return (0, 0);
        return (entry.Rx[hour], entry.Tx[hour]);
    }

    public void Add(long rx, long tx)
    {
        if (rx <= 0 && tx <= 0) return;

        var now = DateTime.Now;
        var today = now.ToString("yyyy-MM-dd");

        var entry = _days.FirstOrDefault(d => d.Date == today);
        if (entry is null)
        {
            entry = new DayEntry { Date = today };
            _days.Add(entry);
        }

        entry.Rx += rx;
        entry.Tx += tx;

        var hourEntry = _hours.FirstOrDefault(h => h.Date == today);
        if (hourEntry is null)
        {
            hourEntry = new HourEntry { Date = today };
            _hours.Add(hourEntry);
        }

        hourEntry.Rx[now.Hour] += rx;
        hourEntry.Tx[now.Hour] += tx;

        if (++_pending >= 15)
        {
            _pending = 0;
            Save();
        }
    }

    private void Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var loaded = JsonSerializer.Deserialize<List<DayEntry>>(File.ReadAllText(FilePath));
                if (loaded is not null)
                {
                    // 只保留最近 90 天
                    var cutoff = DateTime.Now.Date.AddDays(-90).ToString("yyyy-MM-dd");
                    _days.AddRange(loaded.Where(d => string.CompareOrdinal(d.Date, cutoff) >= 0));
                }
            }

            if (File.Exists(HourPath))
            {
                var loadedHours = JsonSerializer.Deserialize<List<HourEntry>>(File.ReadAllText(HourPath));
                if (loadedHours is not null)
                {
                    // 按小时的数据只保留最近 7 天
                    var cutoff = DateTime.Now.Date.AddDays(-7).ToString("yyyy-MM-dd");
                    _hours.AddRange(loadedHours.Where(h => string.CompareOrdinal(h.Date, cutoff) >= 0));
                }
            }
        }
        catch
        {
            // 历史数据损坏时从空开始，不影响当前统计
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(_days, new JsonSerializerOptions { WriteIndented = true }));
            File.WriteAllText(HourPath, JsonSerializer.Serialize(_hours, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 写入失败不影响运行
        }
    }
}
