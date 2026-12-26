# VncHarbor

面向 Windows 的轻量 VNC 连接管理器，使用 TigerVNC Viewer 作为独立连接后端。

## 便携版 v0.1.0

1. 获取验收通过的 `VncHarbor-win-x64.zip` 和同一构建的 `.sha256`；可用 `Get-FileHash .\VncHarbor-win-x64.zip -Algorithm SHA256` 核对摘要。
2. Windows 10 2004（19041）或更新的 x64 Windows：将整个 ZIP 解压到新目录，双击 `VncHarbor.App.exe`。自包含包包含 .NET 运行时和实际 runtime pack 提供的许可/第三方声明及许可来源清单（`notices/`），无需额外安装 .NET。不要只复制 EXE。
3. 首次启动默认显示空目录，**Settings → TigerVNC Viewer** 可检测现有 Viewer、手动指定可信 exe 或主动下载并校验官方便携 Viewer；应用不会自行下载或安装。通过 New 添加连接。
4. 更新时退出 VncHarbor，将新 ZIP 解压到新目录再启动。当前用户的连接、应用设置、预览和凭据仍在 AppData/Windows 凭据管理器中，不随 ZIP 迁移。删除应用目录不会删除这些本地数据。

当前为 v0.1.0 验收阶段；正式公开和 Release 由维护者确认。ZIP 不附带 TigerVNC。

## v0.1 产品目标

- 简洁美观的 Windows 11 Fluent 风格：卡片/列表视图、单层分组、收藏、跨分组搜索、名称/最近连接排序、浅色/深色/跟随系统主题。主页突出远程桌面预览，低频操作收纳到右键菜单或悬停，高级选项折叠。
- 用户选择是否加密保存密码（默认不保存）；双击卡片打开独立 TigerVNC 窗口，已打开则恢复并激活现有窗口。同一连接卡片默认一个会话，管理器同一用户配置目录只运行一个实例（可打开多个独立 Viewer 窗口）；状态点仅显示本地会话打开状态，不主动探测服务器。
- 连接期间低频更新每条连接最近有效桌面缩略图，断开后保留；无有效图使用占位图，保存失败保留旧图；不设单连接关闭预览开关。
- Viewer 默认不安装；可自动检测（含 Scoop）、手动指定路径，或用户主动下载/安装官方便携版。每个连接可设画质、压缩、只读等高级参数。
- 主窗口关闭可选直接退出（默认）或最小化到托盘；保留已打开的 Viewer，会话重启后尽力识别。
- Windows 10 2004（19041）及后续版本 x64 便携 ZIP，解压即可运行，首版不做安装包。用户数据存本机 AppData，不需要账号、云服务或自建 VNC Server。

## 技术方案

- C#、WPF、MVVM，应用目标 .NET 10 LTS（Windows x64）；构建使用 `global.json` 固定的 .NET 11 SDK，以兼容 SHA-256 Git 仓库的 SourceLink。界面遵循 [UI 设计规范](docs/UI_GUIDELINES.md)。
- TigerVNC Viewer (`vncviewer.exe`) 由独立进程启动；支持检测、手动选择和用户主动管理官方 Viewer。应用 ZIP 不捆绑第三方程序。初版不 fork、不嵌入 Viewer 窗口、不实现 RFB 协议。
- JSON 保存非敏感配置；Windows 凭据管理器按本机当前 Windows 用户、连接 ID 和密码版本保存通用凭据。同一用户下的其他进程也可能读取这些凭据。
- Windows Graphics Capture 仅捕获明确符合 TigerVNC 桌面特征且与受管连接进程匹配的窗口，按连接 ID 保存最近有效缩略图。捕获失败、最小化或出现独立认证/证书/错误窗口时保留旧图或占位图；仅忽略已核验的非交互 FLTK timer 窗口，不放宽其他可见窗口的歧义检查。

## 初版工作范围

详细范围及验收以 [v0.1 父任务 #1](https://github.com/Drunk-Dream/VncHarbor/issues/1) 及子 Issue 为准。标签页内嵌、SSH 隧道管理、跨平台、云同步、多层分组和安装包暂不纳入；[Scoop 分发接入 #10](https://github.com/Drunk-Dream/VncHarbor/issues/10) 留待首版验收、发布及确定目标 bucket 之后。

## 当前使用方式

- 通过 New 新建连接。名称去除首尾空白，全局不区分大小写且不可重名。地址填域名、IPv4 或不带方括号的 IPv6，TCP 端口单独填写 1–65535，默认 5900。界面显示的地址用于辨识。TigerVNC 的 `host:display` 指显示号，`host::port` 才指定 TCP 端口，均不要填入 Host。
- 右键连接可打开、手动连接、编辑、移动（修改分组）、复制、收藏或删除。启动中或窗口仍打开的连接，需先关闭 Viewer 再删除。副本有独立 ID，不继承凭据、连接或截图时间。左栏可创建单层分组，右键改名或删除分组，组内连接保留并移至未分组。分组名不可重复或使用内置分类名。
- Ctrl+F 按名称、地址或分组跨组搜索，清空后恢复原分类。Ctrl+1/2 切换卡片/列表，按名称或最近连接时间排序，未连接过的排在最近记录之后。选中后可用 Shift+F10 打开菜单、F2 编辑、Delete 删除。
- 非秘密数据保存在 `%LOCALAPPDATA%\VncHarbor\connections.json`。保存时原子替换，上一版保留为 `.bak`。损坏时提示并读取可用备份，无可用备份时显示空目录。下次保存会将损坏的原件另存为 `.damaged-*`。版本不支持、读取失败或其他窗口已修改时，先检查文件再重启。
- 默认不保存密码，连接时由 TigerVNC 提示输入。勾选 Save password 后输入密码并保存。编辑时按配置显示保存状态，不读取或回填密码。留空保留原密码，输入新值替换，取消勾选并保存则清除。修改主机、端口或用户名后需重新输入或取消勾选。取消编辑不会改变已保存的密码。删除连接会删除对应凭据。
- 保存时先写新版本，再发布配置并清理旧版本。两处存储无法同时提交。`connections.json.credential-pending` 只记录待核对的 ID，重启或再次保存时重试清理，请勿手动删除。清理失败时检查 Windows 凭据管理器和目录写权限。配置备份不备份密码。恢复旧文件、换用户或凭据失效后可重新编辑输入或改为手动认证。若目录丢失，可在凭据管理器中核对并移除不再需要的 `VncHarbor/<连接 ID>/<版本 ID>` 项。
- 在 **Settings → TigerVNC Viewer** 查看实际可执行文件路径、来源及版本。自动查找 Scoop 目录及 shim 指向的文件、Program Files、安装记录与本地 PATH；也可用 Browse 选择用户信任的 Windows x64 TigerVNC Viewer。程序检查 PE 和 TigerVNC 版本资源以帮助识别 Viewer，不绑定特定发行版本。手动路径保存在同目录 `viewer.txt`，失效时可重新选择，或用 Auto-detect 清除手动路径，即使现在未找到 Viewer 也能保存自动模式。使用官方或用户信任的安装目录；VncHarbor 不对所选程序及其依赖库提供独立安全隔离。应用不自动下载或安装。
- 设置页主动 Check release 检查官方稳定版本（需要网络），选择 Download 下载并验证，确认使用已验证版本后 Save Viewer 才切换。仅下载官方 Windows x64 Viewer-only 便携 exe，存放在 `%LOCALAPPDATA%\VncHarbor\viewer-managed\<版本>`，无需管理员权限，不执行安装程序。更新保留旧版本，取消、传输或校验失败不改变当前选择。Remove 只移除本应用管理的副本；使用中的副本不能移除，第三方安装不被修改。托管副本保存所下载版本与下载验证成功后独立计算的本地 SHA-256，启动时在锁定的可执行文件上复核；本地文件变更时拒绝使用，可移除并重新下载。每次主动检查从官方 GitHub 最新稳定发布识别版本和精确 x64 文件；优先采用官方发布的 SHA-256。SourceForge 发行文件则读取该版本目录中对应文件的官方 SHA-256 或 SHA-1；官方文件元数据不可用或缺少摘要时，可使用 Scoop Extras 中版本、架构和官方 URL 完全一致的 SHA-256/SHA-1。SHA-1 是传输完整性校验，不能提供数字签名级的发布者认证；缺少可信摘要或校验失败不安装。无需随每次上游发行更新 VncHarbor 的版本白名单。下载校验成功后独立计算本地 SHA-256，供托管副本启动时核验。用户已有安装、PATH、Scoop 及手动路径仍可直接使用，不要求运行时固定摘要。
- 双击卡片或列表行、按 Enter 或选 Open。Starting 表示正在启动，Open 表示本地 Viewer 的可见交互窗口已打开（包括认证或错误对话框；排除经过身份和极小尺寸核验的内部 FLTK timer 窗口），再次打开将尝试恢复并激活它。Closed 后可以重试。最近使用时间记录首次打开本地窗口的时间，不代表登录成功。Windows 可能限制前台切换，可从任务栏切换。
- 画质和压缩为 0–9，画质会关闭 Viewer 自动选择，压缩会启用自定义压缩级别。只读可显式开关。三项未设置时均保留 Viewer 默认值。选项在下一次启动时生效。
- 保存密码后，在用户发起新会话时读取 Windows 凭据管理器。TigerVNC 1.13.1 及后续兼容版本支持子进程环境变量自动认证（参见 [认证逻辑](https://github.com/TigerVNC/tigervnc/blob/v1.16.2/vncviewer/UserDialog.cxx#L99-L113)）：仅为该进程设置 `VNC_PASSWORD`，配置了用户名时同时设置 `VNC_USERNAME`。在自动认证模式中，保留当前 Viewer 配置的 SecurityTypes 顺序，排除 Plain 和 TLSPlain；未配置时使用兼容的官方默认类型，普通 VncAuth、TLSVnc 和 X509Vnc 等仍可自动认证。凭据不可用、认证接口不兼容、没有可用认证类型或非 ASCII 凭据可能存在 Windows 窄字符转换风险时，提示手动输入。右键 **Connect manually** 可仅本次使用 Viewer 手动认证，不删除已保存密码，并清除继承的认证环境变量。证书确认交给 Viewer。同一 Windows 用户或高权限进程可能读取进程环境；请只运行可信 Viewer 及其依赖库。

- 每条连接卡片在成功识别桌面后自动低频采集（约 20 秒一次有效桌面捕获），缩略图等比显示，实际最近捕获时间见连接详情。预览仅存储于 `%LOCALAPPDATA%\VncHarbor\previews`，每个连接一份绑定端点及用户名的图像与时间记录；退出、断线、最小化或采集失败保留最近有效画面。右键 Clear preview 清除现有预览，仍在连接时后续有效帧可再次更新。删除连接或更改主机、端口、用户名时清理旧预览；恢复配置备份时不会加载属于其他端点的缓存。无法保证捕获关闭瞬间的精确画面。预览可能包含远程桌面敏感内容，请注意本机账户和目录访问权限。

- 点击主页 Settings 齿轮直接打开统一设置窗口。General 选择 System（默认跟随 Windows）、Light 或 Dark，以及关闭主窗口时直接退出（默认）或最小化到系统托盘；Save General 后立即生效，并原子保存至 `%LOCALAPPDATA%\VncHarbor\application.json`。TigerVNC Viewer 页独立 Save Viewer，切换页面保留未保存的选择，页签 `*` 表示有未保存更改；关闭时可取消更改，已保存设置及已确认的下载和移除保持有效。托盘图标双击或右键 Open VncHarbor 恢复窗口，右键 Exit 明确退出。正常退出管理器不终止独立 Viewer，并在同目录 `sessions.json` 记录受管连接 ID、PID 与账户标识、进程启动时间、Windows 会话和程序路径的摘要。重启核对已启动的 Viewer，窗口尚未出现时继续本地等待；窗口操作仍核验当前窗口的所有权。无法验证的会话忽略；旧版本 HWND 绑定的恢复记录不会沿用。重复启动同一配置目录的管理器恢复已有主窗口，不另开管理器，也不探测服务器在线。

## 构建与验证
 
GitHub Actions 的 Windows Runner 使用 .NET 11 SDK 构建目标 .NET 10 LTS、运行单元测试、生成 Windows x64 自包含便携 ZIP 并执行解压启动冒烟测试。完整连接功能以 [v0.1 任务](https://github.com/Drunk-Dream/VncHarbor/issues/1) 为准。
 
在 Windows、.NET 11 SDK 和 .NET 10 Runtime 环境中可选手动复现（.NET 10 SDK 的 SourceLink 暂不能处理 SHA-256 Git 对象 ID）：
 
```powershell
dotnet restore VncHarbor.slnx
dotnet build VncHarbor.slnx -c Release --no-restore
dotnet test VncHarbor.slnx -c Release --no-build --no-restore
./scripts/package-portable.ps1
```
 
普通 PR Actions 仍执行编译、单元测试、自包含发布、临时 ZIP 解压及完整冒烟验证，仅上传小型测试结果，不默认保存便携 ZIP 或截图。需要产物时，在 Actions 手动运行 Windows cloud build：`screenshots` 默认 `none`，可填 `all` 或逗号分隔的精确 PNG 文件名（可从冒烟日志 `Smoke screenshot choices:` 查阅，例如 `11-new-light.png,26-previews-light.png`）；勾选 `upload_portable` 才上传便携 ZIP 和 SHA-256；验收构建另勾选 `require_real_viewer`，要求官方 Viewer 固定样本可用，避免网络不可用导致真实连接测试被跳过。截图仅渲染选中的场景，产物自动保留 7 天。

`--preview-data` 使用内存中的合成目录。`--smoke-test` 检查卡片、列表、主题、布局与对话框，通过临时目录验证保存和重载，通过便携程序自身创建无网络的合成子进程和窗口，检查打开、复用、恢复、关闭重连与凭据隔离。在当前用户的 Windows 凭据管理器中用随机测试 ID 写入、读取并清除合成凭据。CI 另在打包后下载固定版本官方 Viewer 测试样本，通过发布文件摘要校验后运行高级选项和 `--version`（不提供服务器地址）；该测试校验独立于应用运行时。可设置 `VNCHARBOR_TEST_VIEWER` 指向上述官方 exe 复现此项。托管下载测试使用受控 HTTP 响应验证版本发现、取消、校验失败、异常重定向、先验证后切换、旧版本保留、托管副本篡改拒绝及移除；有固定官方测试样本时同时验证真实 PE/版本及文件完整性。不读写真实连接目录。官方 Viewer 样本可用时，单独构建测试专用回环 RFB 夹具（`tests/VncHarbor.RfbFixture`，不进入 ZIP），在两个 127.0.0.1 临时端口提供有不同合成密码和不同纯色桌面的 VncAuth 服务。客户端从真实 Windows 凭据管理器读取凭据，通过官方 Viewer 验证认证与实际桌面窗口，再检查重复打开、关闭隔离、会话恢复、重新连接、删除与本地清理；夹具独立验证认证及帧传输次数。在支持 WGC 的环境中验证两台真实协议连接的缩略图颜色与缓存隔离。失败、捕获不可用或缺少官方样本会明确记录。没有访问用户真实远程服务器。测试还在临时目录验证预览保存、隔离、清除、重载和无效帧保留、旧账户备份隔离及独立进程单实例启动/激活；还验证统一设置入口、主题和关闭行为的保存/取消/失败、旧偏好迁移、跨页草稿保留及实际程序重启应用主题、真实 WPF 主窗口隐藏与恢复、原生托盘菜单回调，以及独立程序默认退出、托盘隐藏与重复启动恢复行为；同时使用独立合成窗口覆盖拒绝错误窗口、失效帧等边界；真实协议连接与独立合成 HWND 捕获分开报告。WGC 不可用时明确标注验证限制。所有场景的布局、实际交互和尺寸验证都正常执行，无需截图。手动导出时可通过 `--smoke-test --screenshot-dir <目录>` 保留全部可用场景，或追加 `--screenshot-select <文件名,文件名>` 只导出所选 PNG；`all`、`none` 也可作为选择值。未知、当前不可用或重复文件名将报错；官方 Viewer 相关截图仅在固定测试样本可用时生成。CI 手动选择的截图见 `shell-preview`。
 
## 开发协作

- [GitHub Issues](https://github.com/Drunk-Dream/VncHarbor/issues) 是需求、验收及任务状态的入口；通过独立分支和 Pull Request 提交变更。
- [START_HERE.md](START_HERE.md)：贡献指南、项目结构和开发入口。 [AGENTS.md](AGENTS.md)：通用开发及仓库维护约定。 [UI_GUIDELINES.md](docs/UI_GUIDELINES.md)：唯一长期 UI 规范。
- 公开发布前需由维护者确认项目授权许可证与 [Microsoft Windows .NET 二进制分发条款](https://github.com/dotnet/core/blob/main/license-information-windows.md)、Git 历史/Issue/PR/日志/产物的隐私检查、实际用户桌面键盘/鼠标及物理多屏 DPI 切换、真实授权服务器部署差异。受控 VncAuth 回环测试不会覆盖用户实际的 TLS、证书、网络条件或远程桌面内容。TigerVNC 为独立第三方程序，应用 ZIP 不再分发 Viewer；如需再分发或修改，应评估其 GPL 义务。

## 参考资料

- [TigerVNC](https://tigervnc.org/) · [Viewer 参数](https://tigervnc.org/doc/vncviewer.html)
- [Windows 凭据管理器](https://learn.microsoft.com/windows/win32/api/wincred/ns-wincred-credentialw)
- [Windows Graphics Capture](https://learn.microsoft.com/windows/uwp/audio-video-camera/screen-capture)
