# VncHarbor

面向 Windows 的轻量 VNC 连接管理器，使用 TigerVNC Viewer 作为独立连接后端。

## v0.1 产品目标

- 简洁美观的 Windows 11 Fluent 风格：卡片/列表视图、单层分组、收藏、跨分组搜索、名称/最近连接排序、浅色/深色/跟随系统主题。主页突出远程桌面预览，低频操作收纳到右键菜单或悬停，高级选项折叠。
- 用户选择是否加密保存密码（默认不保存）；双击卡片打开独立 TigerVNC 窗口，已打开则恢复并激活现有窗口。同一连接卡片默认一个会话；状态点仅显示本地会话打开状态，不主动探测服务器。
- 连接期间低频更新每条连接最近有效桌面缩略图，断开后保留；无有效图使用占位图，保存失败保留旧图；不设单连接关闭预览开关。
- Viewer 默认不安装；可自动检测（含 Scoop）、手动指定路径，或用户主动下载/安装官方便携版。每个连接可设画质、压缩、只读等高级参数。
- 主窗口关闭可选直接退出（默认）或最小化到托盘；保留已打开的 Viewer，会话重启后尽力识别。
- Windows x64 便携 ZIP，解压即可运行，首版不做安装包。用户数据存本机 AppData，不需要账号、云服务或自建 VNC Server。

## 技术方案

- C#、WPF、MVVM；优先使用机器可用的 .NET 10 LTS SDK（Windows x64），在首个工程 Issue 中确认工具链。
- TigerVNC Viewer (`vncviewer.exe`) 由独立进程启动；支持已安装版本的自动检测、手动路径和用户主动下载经验证的官方便携 Viewer，应用 ZIP 不捆绑第三方程序。初版不 fork、不嵌入 Viewer 窗口、不实现 RFB 协议。
- JSON 保存非敏感配置；Windows DPAPI CurrentUser 或 Windows Credential Manager 保存凭据；临时凭据交接范围严格限制到该连接的子进程。
- Windows Graphics Capture 优先捕获对应 Viewer 的最后有效桌面画面，按连接 ID 保存缩略图，失败时保留旧图或占位图，并支持清理。

## 初版工作范围

详细范围及验收以 [v0.1 父任务 #1](https://github.com/Drunk-Dream/VncHarbor/issues/1) 及子 Issue 为准。标签页内嵌、SSH 隧道管理、跨平台、云同步、多层分组和安装包暂不纳入；[个人 Scoop 仓库接入 #10](https://github.com/Drunk-Dream/VncHarbor/issues/10) 留待首版验收、公开发布和对应仓库授权之后。

## 构建与试验（Issue #2）
 
本分支用于验证全云端开发：Dot 自有子代理负责实现，GitHub Actions 的 Windows Runner 使用 .NET 11 SDK 构建目标 .NET 10 LTS、单元测试、Windows x64 自包含发布、便携 ZIP 打包与解压启动冒烟测试。首版仅为空主界面与工程骨架，暂不提供实际 VNC 连接功能。
 
在 Windows、.NET 11 SDK 和 .NET 10 Runtime 环境中可选手动复现（.NET 10 SDK 的 SourceLink 暂不能处理 SHA-256 Git 对象 ID）（日常开发无需所有者本机执行）：
 
```powershell
dotnet restore VncHarbor.slnx
dotnet build VncHarbor.slnx -c Release --no-restore
dotnet test VncHarbor.slnx -c Release --no-build --no-restore
dotnet publish src/VncHarbor.App/VncHarbor.App.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish
```
 
PR 对应 Actions 页面在编译与测试通过后提供便携 ZIP 及 SHA-256，开发产物自动保留 7 天。冒烟测试使用空白界面和本地用户数据路径，不访问真实 VNC 服务器；成功仅验证当前空壳启动与基础交互，后续连接、窗口捕获及真实设备测试仍按对应 Issue 验收。
 
## 开发协作

- 以 [GitHub Issues](https://github.com/Drunk-Dream/VncHarbor/issues) 为任务与验收的权威来源；按 Issue 中的依赖顺序开发。
- 所有者与 Dot 对齐需求，Dot 维护 Issues、任务依赖、必要决策与交接；所有者手动启动本地 Codex，按 Issue 开发。Codex 从根目录 `AGENTS.md` 获取协作约定，从 `START_HERE.md` 获取交接入口，在对应 Issue 下报告进度、测试和待确认问题。
- 本仓库在 v0.1 验收完成前保持私密。公开前由仓库所有者决定许可证及公开时机。TigerVNC 为独立第三方程序，若之后需要再分发或修改它，应另行评估其 GPL 义务。

## 参考资料

- [TigerVNC](https://tigervnc.org/) · [Viewer 参数](https://tigervnc.org/doc/vncviewer.html)
- [Windows DPAPI](https://learn.microsoft.com/dotnet/api/system.security.cryptography.protecteddata)
- [Windows Graphics Capture](https://learn.microsoft.com/windows/uwp/audio-video-camera/screen-capture)
