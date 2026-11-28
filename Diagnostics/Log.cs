using System;
using System.Globalization;
using System.IO;
using System.Linq;

namespace XHotspot.Diagnostics;

internal static class Log
{
    private static readonly string Path = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XHotspot", "log.txt");

    private static readonly string BackupPath = System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XHotspot", "log.old.txt");

    // 超过 1 MB 轮转一次（保留上一份），超过 30 天的条目自动裁剪
    private const long MaxBytes = 1024 * 1024;
    private static readonly TimeSpan MaxAge = TimeSpan.FromDays(30);
    private static bool _trimmed;

    public static void Write(string message)
    {
        try
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(Path)!);

            if (!_trimmed)
            {
                _trimmed = true;
                TrimOldEntries();
            }

            if (File.Exists(Path) && new FileInfo(Path).Length > MaxBytes) Rotate();

            File.AppendAllText(Path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}  {message}{Environment.NewLine}");
        }
        catch
        {
            // 日志失败不影响主流程
        }
    }

    /// <summary>超过 1 MB：把当前日志改名为 log.old.txt（只保留上一份），然后重新开始写。</summary>
    private static void Rotate()
    {
        try
        {
            if (File.Exists(BackupPath)) File.Delete(BackupPath);
            File.Move(Path, BackupPath);
        }
        catch
        {
            // 轮转失败时至少把当前文件清空，避免无限增长
            try { File.WriteAllText(Path, string.Empty); } catch { }
        }
    }

    /// <summary>丢弃 30 天前的日志行；整份都过期时直接删除。</summary>
    private static void TrimOldEntries()
    {
        if (!File.Exists(Path)) return;

        var cutoff = DateTime.Now - MaxAge;
        if (File.GetLastWriteTime(Path) < cutoff)
        {
            try { File.Delete(Path); } catch { }
            return;
        }

        try
        {
            var lines = File.ReadAllLines(Path);
            var kept = lines
                .Where(line => !TryParseTimestamp(line, out var time) || time >= cutoff)
                .ToArray();

            if (kept.Length != lines.Length) File.WriteAllLines(Path, kept);
        }
        catch
        {
            // 裁剪失败不影响后续写入
        }
    }

    private static bool TryParseTimestamp(string line, out DateTime time)
    {
        time = default;
        if (line.Length < 19) return false;

        return DateTime.TryParseExact(line.Substring(0, 19), "yyyy-MM-dd HH:mm:ss",
            CultureInfo.InvariantCulture, DateTimeStyles.None, out time);
    }
}
