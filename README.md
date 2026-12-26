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

- C#、WPF、MVVM，应用目标 .NET 10 LTS（Windows x64）；构建使用 `global.json` 固定的 .NET 11 SDK，以兼容 SHA-256 Git 仓库的 SourceLink。界面遵循 [UI 设计规范](docs/UI_GUIDELINES.md)。
- TigerVNC Viewer (`vncviewer.exe`) 由独立进程启动；支持已安装版本的自动检测、手动路径和用户主动下载经验证的官方便携 Viewer，应用 ZIP 不捆绑第三方程序。初版不 fork、不嵌入 Viewer 窗口、不实现 RFB 协议。
- JSON 保存非敏感配置；Windows 凭据管理器按本机当前 Windows 用户、连接 ID 和密码版本保存通用凭据。同一用户下的其他进程也可能读取这些凭据。
- Windows Graphics Capture 优先捕获对应 Viewer 的最后有效桌面画面，按连接 ID 保存缩略图，失败时保留旧图或占位图，并支持清理。

## 初版工作范围

详细范围及验收以 [v0.1 父任务 #1](https://github.com/Drunk-Dream/VncHarbor/issues/1) 及子 Issue 为准。标签页内嵌、SSH 隧道管理、跨平台、云同步、多层分组和安装包暂不纳入；[Scoop 分发接入 #10](https://github.com/Drunk-Dream/VncHarbor/issues/10) 留待首版验收、发布及确定目标 bucket 之后。

## 当前使用方式

- 通过 New 新建连接。名称去除首尾空白，全局不区分大小写且不可重名。地址填域名、IPv4 或不带方括号的 IPv6，TCP 端口单独填写 1–65535，默认 5900。界面显示的地址用于辨识。TigerVNC 的 `host:display` 指显示号，`host::port` 才指定 TCP 端口，均不要填入 Host。
- 右键连接可编辑、移动（修改分组）、复制、收藏或删除。副本有独立 ID，不继承凭据、连接或截图时间。左栏可创建单层分组，右键改名或删除分组，组内连接保留并移至未分组。分组名不可重复或使用内置分类名。
- Ctrl+F 按名称、地址或分组跨组搜索，清空后恢复原分类。Ctrl+1/2 切换卡片/列表，按名称或最近连接时间排序，未连接过的排在最近记录之后。选中后可用 Shift+F10 打开菜单、F2 编辑、Delete 删除。
- 非秘密数据保存在 `%LOCALAPPDATA%\VncHarbor\connections.json`。保存时原子替换，上一版保留为 `.bak`。损坏时提示并读取可用备份，无可用备份时显示空目录。下次保存会将损坏的原件另存为 `.damaged-*`。版本不支持、读取失败或其他窗口已修改时，先检查文件再重启。
- 默认不保存密码，连接时由 TigerVNC 提示输入。勾选 Save password 后输入密码并保存。编辑时按配置显示保存状态，不读取或回填密码。留空保留原密码，输入新值替换，取消勾选并保存则清除。修改主机、端口或用户名后需重新输入或取消勾选。取消编辑不会改变已保存的密码。删除连接会删除对应凭据。
- 保存时先写新版本，再发布配置并清理旧版本。两处存储无法同时提交。`connections.json.credential-pending` 只记录待核对的 ID，重启或再次保存时重试清理，请勿手动删除。清理失败时检查 Windows 凭据管理器和目录写权限。配置备份不备份密码。恢复旧文件、换用户或凭据失效后可重新编辑输入或改为手动认证。若目录丢失，可在凭据管理器中核对并移除不再需要的 `VncHarbor/<连接 ID>/<版本 ID>` 项。
- 画质、压缩、只读为可选设置，默认沿用 Viewer。双击或 Enter 预留 Viewer 接口，尚不会启动进程、执行认证、更新连接时间或捕获桌面。会话、截图分别见 #5、#6。

## 构建与验证
 
GitHub Actions 的 Windows Runner 使用 .NET 11 SDK 构建目标 .NET 10 LTS、运行单元测试、生成 Windows x64 自包含便携 ZIP 并执行解压启动冒烟测试。完整连接功能以 [v0.1 任务](https://github.com/Drunk-Dream/VncHarbor/issues/1) 为准。
 
在 Windows、.NET 11 SDK 和 .NET 10 Runtime 环境中可选手动复现（.NET 10 SDK 的 SourceLink 暂不能处理 SHA-256 Git 对象 ID）：
 
```powershell
dotnet restore VncHarbor.slnx
dotnet build VncHarbor.slnx -c Release --no-restore
dotnet test VncHarbor.slnx -c Release --no-build --no-restore
dotnet publish src/VncHarbor.App/VncHarbor.App.csproj -c Release -r win-x64 --self-contained true -o artifacts/publish
```
 
PR 对应 Actions 页面在编译与测试通过后提供便携 ZIP 及 SHA-256，开发产物自动保留 7 天。`--preview-data` 使用内存中的合成目录。`--smoke-test --screenshot-dir <目录>` 检查卡片、列表、主题、布局与对话框，通过临时目录验证保存和重载，使用模拟 Viewer，另以随机测试 ID 在当前用户的 Windows 凭据管理器中写入、读取并清除合成测试凭据。不读写真实连接目录、不访问 VNC 服务器。CI 截图见 `shell-preview`。
 
## 开发协作

- [GitHub Issues](https://github.com/Drunk-Dream/VncHarbor/issues) 是需求、验收及任务状态的入口；通过独立分支和 Pull Request 提交变更。
- [START_HERE.md](START_HERE.md)：贡献指南、项目结构和开发入口。 [AGENTS.md](AGENTS.md)：通用开发及仓库维护约定。 [UI_GUIDELINES.md](docs/UI_GUIDELINES.md)：唯一长期 UI 规范。
- 公开发布前需完成相应验收、隐私和许可证检查。TigerVNC 为独立第三方程序，如需再分发或修改，应评估其 GPL 义务。

## 参考资料

- [TigerVNC](https://tigervnc.org/) · [Viewer 参数](https://tigervnc.org/doc/vncviewer.html)
- [Windows 凭据管理器](https://learn.microsoft.com/windows/win32/api/wincred/ns-wincred-credentialw)
- [Windows Graphics Capture](https://learn.microsoft.com/windows/uwp/audio-video-camera/screen-capture)
