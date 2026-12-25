# VncHarbor

面向 Windows 的轻量 VNC 连接管理器，使用 TigerVNC Viewer 作为独立连接后端。

## v0.1 产品目标

- 以卡片管理多个 VNC 连接（名称、地址、端口/显示编号、分组、最近连接时间）。
- 安全保存每个连接的密码，双击卡片打开 TigerVNC 窗口；也允许每次手动认证。
- 每台服务器保留一张最近有效桌面缩略图，断开后在卡片中显示，连接后自动更新。
- Windows 本机运行，用户数据本地保存；不需要账号、云服务或自建 VNC Server。

## 技术方案

- C#、WPF、MVVM；优先使用机器可用的 .NET 10 LTS SDK（Windows x64），在首个工程 Issue 中确认工具链。
- 系统安装的 TigerVNC Viewer (`vncviewer.exe`) 由独立进程启动；支持 Scoop 安装和手动选路径。初版不 fork、不嵌入 Viewer 窗口、不实现 RFB 协议。
- JSON 保存非敏感配置；Windows DPAPI CurrentUser 或 Windows Credential Manager 保存凭据；临时凭据交接范围严格限制到该连接的子进程。
- Windows Graphics Capture 优先捕获对应 Viewer 的最后有效桌面画面，按连接 ID 保存缩略图，失败时保留旧图或占位图，并支持清理。

## 初版工作范围

连接列表、配置编辑、安全登录、启动/关闭独立 Viewer、最后画面预览、Windows 本地验证与打包。标签页内嵌、SSH 隧道管理、跨平台、云同步和集成其他后端留待以后单独立项。

## 开发协作

- 以 [GitHub Issues](https://github.com/Drunk-Dream/VncHarbor/issues) 为任务与验收的权威来源；按 Issue 中的依赖顺序开发。
- Codex 从根目录 `AGENTS.md` 读取协作约定，并从 `START_HERE.md` 读取当前交接入口。
- 本仓库在 v0.1 验收完成前保持私密。公开前由仓库所有者决定许可证及公开时机。TigerVNC 为独立第三方程序，若之后需要再分发或修改它，应另行评估其 GPL 义务。

## 参考资料

- [TigerVNC](https://tigervnc.org/) · [Viewer 参数](https://tigervnc.org/doc/vncviewer.html)
- [Windows DPAPI](https://learn.microsoft.com/dotnet/api/system.security.cryptography.protecteddata)
- [Windows Graphics Capture](https://learn.microsoft.com/windows/uwp/audio-video-camera/screen-capture)
