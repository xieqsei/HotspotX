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
    private static string SchemaPath => Path.Combine(Folder, "traffic.schema");

    // 2 = 下载/上传按「客户端视角」记录（旧版把两个方向记反了，加载时自动互换）
    private const string SchemaVersion = "2";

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
                    // 按天数据长期保留
                    _days.AddRange(loaded);
                }
            }

            if (File.Exists(HourPath))
            {
                var loadedHours = JsonSerializer.Deserialize<List<HourEntry>>(File.ReadAllText(HourPath));
                if (loadedHours is not null)
                {
                    // 按小时的数据保留最近 30 天
                    var cutoff = DateTime.Now.Date.AddDays(-30).ToString("yyyy-MM-dd");
                    _hours.AddRange(loadedHours.Where(h => string.CompareOrdinal(h.Date, cutoff) >= 0));
                }
            }

            // 旧版本记录的方向与界面标签相反，升级后一次性互换，保证历史与实时口径一致
            if (!File.Exists(SchemaPath))
            {
                foreach (var day in _days) (day.Rx, day.Tx) = (day.Tx, day.Rx);
                foreach (var hour in _hours) (hour.Rx, hour.Tx) = (hour.Tx, hour.Rx);
                Save();
                try { File.WriteAllText(SchemaPath, SchemaVersion); } catch { }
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

            // 没有数据就不落盘，避免产生空文件
            if (_days.Count > 0)
                File.WriteAllText(FilePath, JsonSerializer.Serialize(_days, new JsonSerializerOptions { WriteIndented = true }));
            else if (File.Exists(FilePath))
                File.Delete(FilePath);

            if (_hours.Count > 0)
                File.WriteAllText(HourPath, JsonSerializer.Serialize(_hours, new JsonSerializerOptions { WriteIndented = true }));
            else if (File.Exists(HourPath))
                File.Delete(HourPath);
        }
        catch
        {
            // 写入失败不影响运行
        }
    }
}
