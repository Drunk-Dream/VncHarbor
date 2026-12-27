# VncHarbor

**Windows 上轻量、便携的 VNC 连接管理器。**

VncHarbor 将常用远程桌面连接集中在一个界面中，使用独立的 [TigerVNC Viewer](https://tigervnc.org/) 建立连接，方便管理多台工作站与服务器。

![VncHarbor 主界面：卡片预览、分组和连接搜索（合成示例）](docs/images/connections.png)

*示例截图来自实际应用的合成数据场景。*

## 主要功能

- 卡片与列表视图、分组、收藏、搜索及排序。
- 卡片与列表共用上下文菜单；快捷键支持搜索、视图切换、连接操作和批量选择。
- 批量导入、导出、移动分组、收藏和删除连接；默认导出不含密码，可选择口令加密导出已保存密码。
- 独立 Viewer 窗口，可同时打开多个连接；重复打开已有连接时尝试恢复其窗口。
- 记住密码可选，通过 Windows 凭据管理器保存。
- 自动保留最近有效的远程桌面缩略图，便于辨认连接。
- 英文、简体中文及跟随 Windows 显示语言；在设置中切换即时生效。
- 浅色、深色及跟随系统主题；可选择关闭退出或最小化到系统托盘。
- 支持检测已安装的 TigerVNC Viewer、手动指定路径，或主动下载官方便携 Viewer。

## 下载与使用

适用于 Windows 10 2004（19041）及更新版本的 x64 Windows。

1. 从 [Releases](https://github.com/Drunk-Dream/VncHarbor/releases) 下载对应版本的 Windows x64 ZIP，并核对同一构建提供的 SHA-256 文件。
2. 确认已安装官方 [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0)（首次使用且未安装时需另外安装）。解压完整 ZIP 至当前 Windows 用户有写权限的目录，双击 `VncHarbor.exe`。请保留其他随包文件。
3. 打开 **Settings → TigerVNC Viewer**，检测已有 Viewer、选择可信的本地程序，或主动检查并下载官方发布版本。应用不会默认安装 Viewer。
4. 点击 **New** 创建连接。主机填写域名、IPv4 或裸 IPv6 地址，TCP 端口单独填写（默认 5900）。双击连接打开远程桌面。

便携 ZIP 不捆绑 TigerVNC 或 .NET Desktop Runtime，包含程序所需的 Windows API 投影依赖，无需安装 VncHarbor 本身。

## 数据、升级与安全

程序首次运行会在可执行文件旁创建 `data/`，连接、设置、托管 Viewer、缩略图和可恢复会话记录均存放在这里。关闭管理器和 Viewer 后，可覆盖解压新版本的程序文件或迁移整个目录；请保留并备份 `data/`。初始 ZIP 不含运行数据。

保存的密码留在当前 Windows 用户的凭据管理器，不随文件夹复制到其他账户或设备；外部 Viewer 的手动绝对路径可能需要重新指定。连接元数据、缩略图也可能包含敏感信息，勿共享 `data/` 或将其置于公共可写目录。连接状态只表示本地 Viewer 窗口是否打开，不会定时探测服务器。缩略图为最近一次有效画面，并非退出时刻的精确截图。

通过 **Settings → About** 查看当前版本、项目链接、许可证及第三方声明，并打开本地日志目录。应用仅保存有容量上限的本地运行日志，不自动上传，不记录连接秘密或屏幕内容。

更多操作及安全细节见 [使用指南](https://github.com/Drunk-Dream/VncHarbor/blob/main/docs/USAGE.md)。与当前发行版对应的完整文档见随包 `SOURCE.txt` 指定的源码版本。

## 从源码构建

项目使用 C# / WPF，目标为 .NET 10；构建 SDK 由 `global.json` 指定。以下打包命令需要干净、已提交的 Git 工作树；从源码压缩包直接构建或发布的方式见贡献指南。在 Windows 中执行：

```powershell
dotnet restore VncHarbor.slnx
dotnet build VncHarbor.slnx -c Release --no-restore
dotnet test VncHarbor.slnx -c Release --no-build --no-restore
./scripts/package-portable.ps1
```

详见 [贡献指南](https://github.com/Drunk-Dream/VncHarbor/blob/main/CONTRIBUTING.md)；欢迎通过 [Issues](https://github.com/Drunk-Dream/VncHarbor/issues) 反馈问题。

## 许可证

Copyright © 2026 VncHarbor contributors. VncHarbor 源码以 GNU GPL-3.0-only 许可发布，见 [LICENSE](LICENSE)。本软件不提供担保。分发包包含相应许可证、源码版本信息及适用的第三方声明；TigerVNC 和 Microsoft .NET 分别遵循其各自许可。VncHarbor 与第三方项目无官方隶属关系。
