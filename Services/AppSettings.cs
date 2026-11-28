using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace XHotspot.Services;

/// <summary>黑名单条目：按 MAC 记忆，附带最后一次见到的 IP。</summary>
public sealed class BlockedDevice
{
    public string Mac { get; set; } = "";
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";
}

/// <summary>本地配置，保存到 %LOCALAPPDATA%\XHotspot\settings.json。</summary>
public sealed class AppSettings
{
    public string Ssid { get; set; } = "";
    public string Passphrase { get; set; } = "";
    public int Band { get; set; }
    public string SourceMode { get; set; } = "auto";
    public string SourceProfile { get; set; } = "";
    public bool AutoStart { get; set; }

    /// <summary>开机自启时是否静默启动（只显示托盘通知，不弹出窗口）。</summary>
    public bool SilentStart { get; set; } = false;

    public bool KeepAlive { get; set; } = true;

    /// <summary>热点开启期间阻止系统休眠（默认开启）。</summary>
    public bool PreventSleep { get; set; } = true;

    /// <summary>无人连接时自动关闭热点。</summary>
    public bool AutoOffEnabled { get; set; } = false;

    /// <summary>无人连接多久后自动关闭热点（分钟）。</summary>
    public int AutoOffMinutes { get; set; } = 10;

    public bool AutoStartHotspot { get; set; } = false;
    public bool CloseToTray { get; set; } = true;

    /// <summary>界面语言：system / zh / en。</summary>
    public string Language { get; set; } = "system";

    /// <summary>应用主题：system / light / dark。</summary>
    public string Theme { get; set; } = "system";

    /// <summary>窗口背景：mica / acrylic / solid。</summary>
    public string Backdrop { get; set; } = "mica";

    /// <summary>当前背景材质是否需要桌面壁纸底图（只有云母模式会叠一层桌面截图）。</summary>
    public bool UsesWallpaper =>
        !string.Equals(Backdrop, "acrylic", StringComparison.Ordinal) &&
        !string.Equals(Backdrop, "solid", StringComparison.Ordinal);

    /// <summary>上次关闭时的窗口客户区宽度（DIP）；0 表示从未调整过，首次启动用默认尺寸。</summary>
    public double WindowWidth { get; set; }

    /// <summary>上次关闭时的窗口客户区高度（DIP）；0 表示从未调整过，首次启动用默认尺寸。</summary>
    public double WindowHeight { get; set; }

    /// <summary>设备黑名单（按 MAC 保存）。</summary>
    public List<BlockedDevice> Blocked { get; set; } = new();

    private static string Folder =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XHotspot");

    private static string FilePath => Path.Combine(Folder, "settings.json");

    public static AppSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                var json = File.ReadAllText(FilePath);
                var loaded = JsonSerializer.Deserialize<AppSettings>(json);
                if (loaded is not null) return loaded;
            }
        }
        catch
        {
            // 配置损坏时回退到默认值
        }

        return new AppSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch
        {
            // 写入失败不影响热点功能
        }
    }
}
