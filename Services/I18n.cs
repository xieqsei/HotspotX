using System;
using System.Collections.Generic;
using System.Globalization;

namespace XHotspot.Services;

/// <summary>
/// 极简双语资源表。界面文案统一用 Key 取词，语言切换时整体重刷。
/// </summary>
public static class I18n
{
    private static readonly Dictionary<string, (string Zh, string En)> Map = new()
    {
        // 应用
        ["app.name"] = ("热点X", "HotspotX"),
        // 导航
        ["nav.header"] = ("导航", "NAVIGATION"),
        ["nav.overview"] = ("总览", "Overview"),
        ["nav.devices"] = ("连接设备控制", "Devices"),
        ["nav.traffic"] = ("流量统计", "Traffic"),
        ["nav.settings"] = ("基础设置", "Settings"),
        ["nav.about"] = ("关于", "About"),
        ["nav.toggle"] = ("展开/收起侧栏", "Toggle navigation pane"),
        ["nav.narrow"] = ("单列布局下无法展开侧栏，拖宽窗口后再试", "Navigation pane can't expand in single-column layout"),

        // 最近活动
        ["act.title"] = ("最近活动", "Recent activity"),
        ["act.today"] = ("今天", "Today"),
        ["act.empty"] = ("暂无活动记录", "No activity yet"),
        ["act.note"] = ("记录本次运行中的热点与设备事件", "Hotspot and device events from this session"),
        ["act.on"] = ("热点已开启 · {0}", "Hotspot on · {0}"),
        ["act.off"] = ("热点已关闭", "Hotspot off"),
        ["act.lan"] = ("独立局域网已开启", "Local network on"),
        ["act.join"] = ("{0} 接入热点", "{0} connected"),
        ["act.leave"] = ("{0} 断开连接", "{0} disconnected"),
        ["act.netOn"] = ("电脑网络已连接 · {0}", "PC network connected · {0}"),
        ["act.netOnPlain"] = ("电脑网络已连接", "PC network connected"),
        ["act.netOff"] = ("电脑网络已断开", "PC network disconnected"),
        ["act.autooff"] = ("无人连接 {0} 分钟，已自动关闭热点", "No devices for {0} min; hotspot turned off"),
        ["act.config"] = ("热点配置已应用", "Hotspot settings applied"),
        ["act.blocked"] = ("{0} 已禁止联网", "{0} blocked"),
        ["act.unblocked"] = ("{0} 已恢复联网", "{0} unblocked"),
        ["act.blacklist"] = ("{0} 已加入黑名单", "{0} blacklisted"),
        ["act.unblacklist"] = ("{0} 已移出黑名单", "{0} removed from blacklist"),

        // 状态
        ["status.on"] = ("广播中", "Broadcasting"),
        ["status.off"] = ("已关闭", "Off"),
        ["status.lan"] = ("局域网", "Local only"),
        ["status.waiting"] = ("等待中", "Waiting"),

        ["hero.title.on"] = ("移动热点已开启", "Hotspot is on"),
        ["hero.title.lan"] = ("独立局域网已开启", "Local network is on"),
        ["hero.title.waiting"] = ("正在等待网络", "Waiting for network"),
        ["hero.title.off"] = ("移动热点已关闭", "Hotspot is off"),
        ["hero.sub.on"] = ("共用「{0}」，已持续运行 {1}", "Sharing \"{0}\" · up for {1}"),
        ["hero.sub.lan"] = ("未共享外网，设备之间可互访 · 已持续运行 {0}", "No internet shared · up for {0}"),
        ["hero.sub.waiting"] = ("网络恢复后会自动重新开启热点", "Hotspot will restart when the network is back"),
        ["hero.sub.off"] = ("打开后附近设备即可连接", "Turn on to let nearby devices connect"),

        ["stats.clients"] = ("当前连接", "Connected"),
        ["stats.clients.value"] = ("{0} 台", "{0}"),
        ["stats.clients.local"] = ("仅局域网", "Local only"),
        ["stats.clients.limit"] = ("上限 {0} 台", "Limit {0}"),
        ["stats.rate"] = ("实时速率", "Live speed"),
        ["stats.rate.peak"] = ("峰值 {0}", "Peak {0}"),
        ["stats.usage"] = ("本次用量", "Session"),
        ["stats.usage.up"] = ("上传 {0}", "Up {0}"),

        // 热点配置
        ["cfg.title"] = ("热点配置", "Hotspot settings"),
        ["cfg.subtitle"] = ("更改后点击应用", "Apply to take effect"),
        ["cfg.ssid"] = ("网络名称（SSID）", "Network name (SSID)"),
        ["cfg.pass"] = ("密码（至少 8 位）", "Password (min. 8 chars)"),
        ["cfg.pass.ph"] = ("至少 8 位字符", "At least 8 characters"),
        ["cfg.showpass"] = ("显示密码", "Show password"),
        ["cfg.band"] = ("频段", "Band"),
        ["band.auto"] = ("自动", "Auto"),
        ["band.auto.tip"] = ("跟随系统自动选择", "Let Windows choose"),
        ["band.24.tip"] = ("2.4 GHz，穿墙好、速度低", "2.4 GHz: better range"),
        ["band.5.tip"] = ("5 GHz，速度快、距离近", "5 GHz: faster, shorter range"),
        ["cfg.source"] = ("共享网络来源", "Shared connection"),
        ["cfg.apply"] = ("应用配置", "Apply"),
        ["src.auto"] = ("自动（当前联网）", "Auto (current)"),
        ["src.off"] = ("关闭网络（仅局域网）", "No internet (local only)"),

        // 会话
        ["session.title"] = ("本次会话", "This session"),
        ["session.uptime"] = ("已运行", "Uptime"),
        ["session.peak"] = ("峰值速率", "Peak speed"),
        ["session.clients"] = ("设备", "Devices"),
        ["devices.card.title"] = ("已连接设备", "Connected devices"),
        ["devices.card.open"] = ("查看全部", "View all"),

        // 设备控制
        ["dev.title"] = ("连接设备控制", "Connected devices"),
        ["dev.subtitle"] = ("查看接入设备，拦截或加入黑名单", "Manage connected devices"),
        ["dev.refresh"] = ("刷新", "Refresh"),
        ["dev.offline"] = ("暂无设备接入", "No devices connected"),
        ["dev.localnote"] = ("独立局域网模式暂不支持枚举设备", "Device list is unavailable in local-only mode"),
        ["dev.col.device"] = ("设备", "Device"),
        ["dev.col.ip"] = ("IP 地址", "IP address"),
        ["dev.col.down"] = ("下行", "Down"),
        ["dev.col.up"] = ("上行", "Up"),
        ["dev.col.actions"] = ("操作", "Actions"),
        ["dev.blockBtn"] = ("禁网", "Block"),
        ["dev.blockedBtn"] = ("已禁网", "Blocked"),
        ["dev.blacklistBtn"] = ("黑名单", "Blacklist"),
        ["dev.unblacklistBtn"] = ("移出", "Remove"),
        ["dev.kick"] = ("踢出", "Kick"),
        ["dev.limit"] = ("限速", "Limit"),
        ["dev.unsupported"] = ("单设备限速与主动踢出依赖系统接口，Windows 移动热点未提供，相关按钮为灰色。禁网与黑名单通过 Windows 防火墙按 IP 生效，首次操作会请求管理员权限。", "Per-device rate limits and kicking rely on system APIs that Windows hotspot does not expose. Blocking and blacklisting use Windows Firewall by IP and need admin rights the first time."),
        ["dev.blacklist.title"] = ("黑名单", "Blacklist"),
        ["dev.blacklist.empty"] = ("黑名单为空", "Blacklist is empty"),
        ["dev.blacklist.note"] = ("设备重新获取 IP 后拦截可能失效，可在列表中重新操作。", "Blocking may expire after a device gets a new IP; use the list to apply it again."),
        ["dev.noIp"] = ("该设备没有可识别的 IP，暂时无法拦截", "No IP available for this device"),
        ["dev.uac"] = ("正在请求管理员权限更新防火墙规则…", "Requesting admin rights to update firewall rules…"),
        ["dev.blocked"] = ("已拦截 {0}", "Blocked {0}"),
        ["dev.unblocked"] = ("已解除对 {0} 的拦截", "Unblocked {0}"),
        ["dev.failed"] = ("操作失败，请检查管理员授权", "Operation failed, check admin permission"),

        // 流量统计
        ["tr.title"] = ("流量统计", "Traffic"),
        ["tr.subtitle"] = ("实时速率与历史用量", "Live speed and usage history"),
        ["tr.down"] = ("下行", "Download"),
        ["tr.up"] = ("上行", "Upload"),
        ["tr.sessionTotal"] = ("本次 {0}", "Session {0}"),
        ["tr.chart.title"] = ("实时速率（近 60 秒）", "Live speed (last 60 s)"),
        ["tr.chart.60s"] = ("60 秒前", "60 s ago"),
        ["tr.chart.now"] = ("现在", "Now"),
        ["tr.chart.peak"] = ("刻度 {0}", "Scale {0}"),
        ["tr.today"] = ("今日", "Today"),
        ["tr.week"] = ("近 7 天", "Last 7 days"),
        ["tr.month"] = ("本月", "This month"),
        ["tr.usage.title"] = ("流量用量", "Usage"),
        ["tr.open.data"] = ("打开本地数据目录", "Open data folder"),
        ["tr.tab.today"] = ("今日", "Today"),
        ["tr.tab.week"] = ("本周", "This week"),
        ["tr.tab.month"] = ("本月", "This month"),
        ["tr.tab.last7"] = ("近 7 日", "Last 7 days"),
        ["tr.tab.last30"] = ("近 30 日", "Last 30 days"),
        ["tr.tab.custom"] = ("自定义", "Custom"),
        ["tr.custom.day"] = ("单日", "Day"),
        ["tr.custom.week"] = ("单周", "Week"),
        ["tr.custom.month"] = ("单月", "Month"),
        ["tr.custom.pick"] = ("选择日期", "Pick a date"),
        ["tr.scale"] = ("刻度 {0}", "Scale {0}"),
        ["tr.bar.tip"] = ("{0}\n下载 {1} · 上传 {2}", "{0}\nDown {1} · Up {2}"),
        ["tr.list.down"] = ("下载", "Down"),
        ["tr.list.up"] = ("上传", "Up"),
        ["tr.session"] = ("本次会话", "This session"),
        ["tr.session.usage"] = ("本次用量", "Session usage"),
        ["tr.session.peak"] = ("峰值", "Peak"),
        ["tr.session.uptime"] = ("运行时长", "Uptime"),
        ["tr.devices.title"] = ("设备流量", "Device traffic"),
        ["tr.devices.note"] = ("Windows 未提供单设备流量计数，此处仅显示在线设备。", "Windows does not expose per-device counters, so only online devices are listed."),
        ["tr.empty"] = ("暂无数据", "No data"),

        // 设置
        ["set.title"] = ("基础设置", "Settings"),
        ["set.subtitle"] = ("语言、主题与窗口外观", "Language, theme and appearance"),
        ["set.lang"] = ("语言", "Language"),
        ["set.lang.system"] = ("跟随系统", "Follow system"),
        ["set.lang.zh"] = ("简体中文", "简体中文"),
        ["set.lang.en"] = ("English", "English"),
        ["set.lang.note"] = ("切换后立即生效。", "Takes effect immediately."),
        ["set.appearance"] = ("外观", "Appearance"),
        ["set.theme"] = ("主题", "Theme"),
        ["set.theme.system"] = ("跟随系统", "Follow system"),
        ["set.theme.light"] = ("浅色", "Light"),
        ["set.theme.dark"] = ("深色", "Dark"),
        ["set.backdrop"] = ("窗口背景", "Backdrop"),
        ["set.backdrop.mica"] = ("云母 (Mica)", "Mica"),
        ["set.backdrop.acrylic"] = ("亚克力 (Acrylic)", "Acrylic"),
        ["set.backdrop.solid"] = ("常规", "Solid"),
        ["set.backdrop.note"] = ("云母更省电、对比更清晰；亚克力透明度更高；常规使用纯色背景。", "Mica is more power efficient; Acrylic is more transparent; Solid uses a plain color."),
        ["set.behavior"] = ("启动与行为", "Startup"),
        ["set.autostart"] = ("开机自启", "Run at startup"),
        ["set.autostart.desc"] = ("登录 Windows 后自动运行到托盘", "Start minimized to the tray after sign-in"),
        ["set.silent"] = ("后台静默启动", "Silent background start"),
        ["set.silent.desc"] = ("登录后不显示窗口，只在通知区域提示", "Start without a window and only notify in the tray"),
        ["set.keepalive"] = ("断网保持热点", "Keep hotspot on when network drops"),
        ["set.keepalive.desc"] = ("网络掉线后自动重开，不必手动操作", "Restart the hotspot automatically after disconnects"),
        ["set.antisleep"] = ("热点时防止休眠", "Prevent sleep while hotspot is on"),
        ["set.antisleep.desc"] = ("热点开启期间阻止电脑睡眠，屏幕仍可自动关闭", "Block system sleep while the hotspot is on; the screen may still turn off"),
        ["eco.title"] = ("节能模式", "Eco mode"),
        ["eco.screen"] = ("立即熄屏", "Turn screen off"),
        ["eco.screen.desc"] = ("关闭显示器，热点和后台任务继续运行", "Turn off the display; hotspot and background tasks keep running"),
        ["eco.screen.btn"] = ("立即熄屏", "Turn off"),
        ["eco.autooff"] = ("自动关闭", "Auto shutdown"),
        ["eco.autooff.desc"] = ("无人连接超过设定时间后自动关闭热点", "Turn off the hotspot after the set time with no devices connected"),
        ["eco.min5"] = ("5 分钟", "5 min"),
        ["eco.min10"] = ("10 分钟", "10 min"),
        ["eco.min15"] = ("15 分钟", "15 min"),
        ["eco.min30"] = ("30 分钟", "30 min"),
        ["set.autohotspot"] = ("启动时自动开热点", "Turn hotspot on at launch"),
        ["set.autohotspot.desc"] = ("程序启动后直接广播热点", "Start broadcasting right after launch"),
        ["set.about"] = ("关于", "About"),
        ["set.about.text"] = ("本地运行 · 无广告 · 不采集任何数据", "Runs locally · no ads · no data collection"),
        ["set.version"] = ("版本 {0}", "Version {0}"),

        // 关于页
        ["about.title"] = ("关于", "About"),
        ["about.subtitle"] = ("版本信息、使用帮助与日志", "Version, help and logs"),
        ["about.appname"] = ("热点X (HotspotX)", "HotspotX"),
        ["about.version"] = ("版本 {0}", "Version {0}"),
        ["about.tagline"] = ("Windows 移动热点工具", "Windows mobile hotspot tool"),
        ["about.author"] = ("作者：xieqsei", "Author: xieqsei"),
        ["about.repo"] = ("github.com/xieqsei/HotspotX", "github.com/xieqsei/HotspotX"),
        ["about.check"] = ("检查更新", "Check for updates"),
        ["about.check.running"] = ("检查中…", "Checking…"),
        ["about.check.none"] = ("已是最新版本（{0}）", "You're on the latest version ({0})"),
        ["about.check.new"] = ("发现新版本 {0}，点击右侧按钮下载", "Version {0} is available — click Download"),
        ["about.check.fail"] = ("检查失败，请检查网络后重试", "Update check failed, check your network and try again"),
        ["about.download"] = ("下载更新", "Download"),
        ["about.features"] = ("功能简介", "Features"),
        ["about.f1"] = ("· 一键开启 Windows 移动热点，无需进入系统设置", "· Turn on the Windows mobile hotspot in one click"),
        ["about.f2"] = ("· 查看并管理已连接设备，支持重命名与黑名单", "· View and manage connected devices, rename or block them"),
        ["about.f3"] = ("· 实时速率曲线，以及按小时、按天的流量统计", "· Live speed chart plus hourly and daily usage statistics"),
        ["about.f4"] = ("· 托盘运行、开机自启与后台静默启动", "· Tray mode, start with Windows, silent background start"),
        ["about.help"] = ("使用帮助", "Getting started"),
        ["about.h1"] = ("1. 在「总览」页设置热点名称与密码，然后点击开启热点", "1. Set the hotspot name and password on Overview, then turn it on"),
        ["about.h2"] = ("2. 在「连接设备控制」页查看在线设备，可重命名或加入黑名单", "2. Check online devices on Devices, rename or blacklist them"),
        ["about.h3"] = ("3. 在「流量统计」页查看历史用量，在「基础设置」页调整外观与启动方式", "3. Review usage on Traffic and adjust appearance on Settings"),
        ["about.limits"] = ("已知限制", "Known limitations"),
        ["about.l1"] = ("· 需要支持移动热点（Wi-Fi Direct）的无线网卡", "· Requires a Wi-Fi adapter that supports Wi-Fi Direct"),
        ["about.l2"] = ("· 同一时间 Windows 仅允许运行一个移动热点", "· Windows allows only one mobile hotspot at a time"),
        ["about.l3"] = ("· 按小时数据保留 1 个月，按天数据长期保存", "· Hourly data is kept for one month, daily data is kept indefinitely"),
        ["about.l4"] = ("· 速率精度取决于网卡驱动的统计方式", "· Speed accuracy depends on the adapter driver"),
        ["about.roadmap"] = ("后续实现", "Roadmap"),
        ["about.r2"] = ("· 流量限额提醒与用量报表导出", "· Data limit alerts and usage report export"),
        ["about.r3"] = ("· 定时开启与关闭热点", "· Scheduled hotspot on/off"),
        ["about.r5"] = ("· 设备上下限速", "· Per-device speed limits"),
        ["about.r6"] = ("· 设备流量统计", "· Per-device traffic statistics"),
        ["about.logs"] = ("运行日志", "Logs"),
        ["about.logs.desc"] = ("日志仅保存在本机，导出文件包含运行状态与错误信息。",
                               "Logs stay on this device; exports include runtime state and errors."),
        ["about.export"] = ("导出日志", "Export logs"),
        ["about.log.done"] = ("日志已导出到桌面", "Log exported to Desktop"),
        ["about.log.empty"] = ("暂无日志可导出", "No logs to export yet"),
        ["about.log.fail"] = ("导出日志失败，请检查桌面写入权限", "Could not export logs, check Desktop permissions"),

        // 提示
        ["hint.datasize"] = ("本地数据当前占用 {0}", "Local data currently uses {0}"),
        ["hint.sharedOn"] = ("已将「{0}」共享给附近设备", "Sharing \"{0}\" with nearby devices"),
        ["hint.fallback5g"] = ("该网卡不支持 5GHz 热点，已自动切换到 2.4GHz", "5 GHz is not supported, switched to 2.4 GHz"),
        ["hint.localResumed"] = ("独立局域网已自动恢复", "Local network restored"),
        ["hint.waitingNetwork"] = ("等待网络恢复，热点将自动重开…", "Waiting for the network, hotspot will restart…"),
        ["hint.resumed"] = ("热点已自动恢复", "Hotspot restored"),
        ["hint.autostartFail"] = ("写入开机自启失败，请检查系统权限", "Could not enable startup, check permissions"),
        ["hint.autostartOn"] = ("已加入开机自启", "Startup enabled"),
        ["hint.autostartOff"] = ("已取消开机自启", "Startup disabled"),
        ["hint.silentOn"] = ("下次开机将静默启动并通知", "Will start silently and notify next time"),
        ["hint.silentOff"] = ("下次开机将正常显示窗口", "Will show the window at next sign-in"),
        ["hint.keepaliveOn"] = ("断网后将自动重开热点", "Hotspot will restart after network drops"),
        ["hint.keepaliveOff"] = ("已关闭断网守护", "Keep-alive disabled"),
        ["hint.antisleepOn"] = ("热点开启期间电脑不会自动休眠", "The PC will not sleep while the hotspot is on"),
        ["hint.antisleepOff"] = ("已允许系统在热点开启时休眠", "System sleep is allowed while the hotspot is on"),
        ["hint.screenOff"] = ("显示器已关闭，移动鼠标或按任意键恢复", "Display off; move the mouse or press a key to wake"),
        ["hint.autooffOn"] = ("无人连接时将自动关闭热点", "Hotspot will turn off when no device is connected"),
        ["hint.autooffOff"] = ("已关闭自动关闭热点", "Auto shutdown disabled"),
        ["hint.autooff"] = ("无人连接，热点已自动关闭", "No devices connected; hotspot turned off"),
        ["hint.autohotspotOn"] = ("下次启动时自动开启热点", "Hotspot will turn on at next launch"),
        ["hint.autohotspotOff"] = ("已取消启动时自动开热点", "Hotspot will not turn on at launch"),
        ["hint.ssidInvalid"] = ("SSID 需为 1–32 个字符", "SSID must be 1-32 characters"),
        ["hint.passInvalid"] = ("密码需为 8–63 个字符", "Password must be 8-63 characters"),
        ["hint.bandLocal"] = ("独立局域网模式下频段由系统自动选择", "Band is chosen by Windows in local mode"),
        ["hint.bandSaved"] = ("频段已保存，开热点后生效", "Band saved, applies when the hotspot starts"),
        ["hint.bandSwitching"] = ("正在切换频段…", "Switching band…"),
        ["hint.bandSwitched"] = ("频段已切换，设备需重新连接", "Band switched, devices must reconnect"),
        ["hint.bandFallback"] = ("{0} 热点无法开启，已自动改用 {1}", "{0} is unavailable, switched to {1}"),
        ["hint.localSelected"] = ("已选择独立局域网，开热点后生效", "Local-only mode selected, applies when the hotspot starts"),
        ["hint.sourceSaved"] = ("来源已保存，开热点后生效", "Source saved, applies when the hotspot starts"),
        ["hint.stopping"] = ("正在关闭系统热点…", "Stopping the system hotspot…"),
        ["hint.switchingSource"] = ("正在切换共享来源…", "Switching the shared connection…"),

        // 底部提示条按页面显示
        ["hint.page.overview"] = ("密码建议包含字母与数字", "Use letters and digits in the password"),
        ["hint.page.devices"] = ("禁网与黑名单通过 Windows 防火墙按 IP 生效，首次操作会请求管理员权限",
                                 "Blocking uses the Windows firewall by IP; the first action asks for admin rights"),
        ["hint.page.traffic"] = ("曲线为最近 60 秒的平均速率，流量数据仅保存在本机",
                                 "Chart shows the last 60 seconds; traffic data stays on this device"),
        ["hint.page.settings"] = ("外观与语言设置会立即保存并生效", "Appearance and language apply immediately"),
        ["hint.page.about"] = ("日志只包含运行状态与错误信息，不会记录账号与密码",
                               "Logs contain only runtime state and errors, never credentials"),

        // 热点服务返回的提示
        ["tether.ok"] = ("热点已开启", "Hotspot turned on"),
        ["tether.off"] = ("热点已关闭", "Hotspot turned off"),
        ["tether.noSource"] = ("当前没有可共享的网络连接", "No sharable network connection"),
        ["tether.inProgress"] = ("正在处理中，请稍候", "Operation in progress"),
        ["tether.wifiOff"] = ("无线网卡不可用，请检查 Wi-Fi 适配器", "Wi-Fi adapter unavailable"),
        ["tether.bbOff"] = ("移动宽带设备已关闭", "Mobile broadband is off"),
        ["tether.limited"] = ("上游网络无 Internet，热点暂不能共享上网", "Upstream has no internet access"),
        ["tether.unknown"] = ("操作失败（未知原因）", "Operation failed for an unknown reason"),
        ["tether.notApplied"] = ("配置未生效，请重试", "Settings did not apply, try again"),
        ["tether.applied"] = ("配置已生效，设备需重新连接", "Applied, devices must reconnect"),
        ["tether.localNotSupported"] = ("无线网卡不支持独立热点模式", "This adapter does not support local-only mode"),
        ["tether.localStartFailed"] = ("独立热点开启失败：{0}", "Could not start local hotspot: {0}"),
        ["tether.localNotReady"] = ("无线网卡尚未就绪，独立热点启动失败", "Adapter not ready, local hotspot failed"),
        ["tether.localTimeout"] = ("独立热点启动超时", "Local hotspot timed out"),
        ["tether.localTimeoutRetry"] = ("独立热点启动超时，请重试", "Local hotspot timed out, try again"),
        ["tether.localFail"] = ("独立热点启动失败", "Could not start the local hotspot"),
        ["tether.localStarted"] = ("独立局域网已开启，设备只能互相访问", "Local network is on; devices can only reach each other"),

        ["duration.seconds"] = ("{0} 秒", "{0}s"),
        ["duration.minutes"] = ("{0} 分钟", "{0} min"),
        ["duration.hourMin"] = ("{0} 小时 {1} 分钟", "{0}h {1}m"),

        ["tray.open"] = ("打开面板", "Open panel"),
        ["tray.close"] = ("关闭热点", "Turn hotspot off"),
        ["tray.openHotspot"] = ("开启热点", "Turn hotspot on"),
        ["tray.exit"] = ("退出", "Exit"),
        ["tray.tipOn"] = ("热点X · 热点已开启 · {0} 台设备", "HotspotX · hotspot on · {0} devices"),
        ["tray.tipOff"] = ("热点X · 热点已关闭", "HotspotX · hotspot off"),
        ["tray.silentTitle"] = ("热点X 已在后台启动", "HotspotX started in background"),
        ["tray.silentBody"] = ("程序已静默运行，可点击托盘图标打开面板", "Running silently; click the tray icon to open"),
        ["tray.autoTitle"] = ("热点X 已随系统启动", "HotspotX started with Windows"),
        ["tray.autoBody"] = ("可点击托盘图标随时打开面板", "Click the tray icon to open the panel anytime"),
    };

    public static bool IsEnglish { get; private set; }

    /// <summary>按设置项（system / zh / en）决定当前界面语言。</summary>
    public static void Configure(string setting)
    {
        IsEnglish = setting switch
        {
            "en" => true,
            "zh" => false,
            _ => !IsChineseSystem()
        };
    }

    private static bool IsChineseSystem()
    {
        try
        {
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
                .Equals("zh", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return true;
        }
    }

    public static string T(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";

        // 支持 "key|参数" 形式，便于服务层携带原始错误信息
        var separator = key.IndexOf('|');
        if (separator > 0)
        {
            var innerKey = key[..separator];
            if (Map.TryGetValue(innerKey, out var formatted))
                return string.Format(IsEnglish ? formatted.En : formatted.Zh, key[(separator + 1)..]);
        }

        return Map.TryGetValue(key, out var value) ? (IsEnglish ? value.En : value.Zh) : key;
    }

    public static string T(string key, params object[] args) => string.Format(T(key), args);
}
