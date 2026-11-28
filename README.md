# HotspotX / 热点X

一个轻量的 Windows 移动热点管理工具，基于 **WinUI 3 + Windows App SDK** 构建。

Windows 自带的移动热点功能很少，开关要翻好几层设置、看不到历史用量、也没有设备管理。HotspotX 把这些能力集中到一个常驻托盘的小工具里。

## 截图

![主页总览](docs/screenshot-overview.png)

## 功能

- **一键开关热点**：不用再进系统设置，支持自定义 SSID（名称）与密码、2.4G / 5G 频段。
- **设备管理**：查看在线设备、重命名、加入黑名单、查看实时速率。
- **实时速率曲线**：上下行速率随时间变化，最近一分钟可见。
- **流量统计**：按小时 / 按天统计用量，支持查看历史。
- **最近活动**：记录热点开关、设备接入与断开、电脑网络断开与恢复。
- **节能模式**：一键熄屏；无人连接超过设定时长后自动关闭热点。
- **防休眠**：热点开启期间阻止电脑睡眠（可关闭），屏幕仍可自动关闭。
- **托盘常驻**：关闭窗口后继续在托盘运行；支持开机自启与后台静默启动，启动时发送系统通知。
- **窗口记忆**：自动记住上次调整的窗口大小。
- **检查更新**：从 GitHub Releases 检查新版本并打开下载页。
- **中英双语**界面。

## 系统要求

- Windows 10 1809（build 17763）或更高版本，推荐 Windows 11。
- 支持移动热点（Wi-Fi Direct）的无线网卡。
- 安装包为 x64 自包含版本，目标机无需预装 .NET 运行时或 Windows App SDK。

## 安装

从 [Releases](https://github.com/xieqsei/HotspotX/releases) 下载最新的 `HotspotX-Setup-x.y.z.exe`，按向导安装即可。

安装位置为 `%LOCALAPPDATA%\Programs\HotspotX`，无需管理员权限；用户数据（设置、流量统计）位于 `%LOCALAPPDATA%\XHotspot`，卸载时保留。

## 从源码构建

需要 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) 和 [Inno Setup 6](https://jrsoftware.org/isinfo.php)（仅打包安装程序时需要）。

```powershell
# 1. 发布自包含版本（含 Windows App SDK 运行时）
dotnet publish XHotspot.csproj -c Release -r win-x64 --self-contained true `
  -p:WindowsAppSDKSelfContained=true -o publish

# 2. 打包安装程序
ISCC.exe /DPublishDir="<仓库路径>\publish" /O"<输出目录>" installer.iss
```

## 目录结构

```
Assets/              图标与图标生成脚本（icon-generator.ps1 是图标唯一来源）
Services/            热点控制、流量统计、设置、通知、更新检查等
MainWindow.xaml(.cs) 主界面与交互逻辑
App.xaml(.cs)        应用入口、单实例与命令行参数
installer.iss        Inno Setup 安装脚本
CHANGELOG.md         更新日志
```

图标由 `Assets/icon-generator.ps1` 生成，exe 内嵌图标、安装程序图标、托盘与界面图标都引用同一份产物。

## 更新日志

见 [CHANGELOG.md](CHANGELOG.md)。

## 许可证

[MIT](LICENSE)

> 本项目为个人开源项目，与 Microsoft 无关。使用移动热点功能需要硬件与驱动支持。
