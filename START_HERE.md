# VncHarbor：本地 Codex 开发入口

首版目标：制作 Windows VNC 连接管理器，保存多个连接与每个连接的凭据；启动本机 TigerVNC 独立窗口，主页卡片显示连接前/上次断开时的最近有效桌面缩略图。在初版完成并经用户验收前仓库保持私密。

## 先读什么
1. 阅读根目录 AGENTS.md、README.md，检查当前工作树。
2. 阅读 [v0.1 父任务 #1](https://github.com/Drunk-Dream/VncHarbor/issues/1)。
3. 从 [#2](https://github.com/Drunk-Dream/VncHarbor/issues/2) 开始，按用户分配的 Issue 执行。若本机已配置 GitHub CLI，运行 `gh issue view 2 --repo Drunk-Dream/VncHarbor` 读取完整验收条件。依赖未完成的任务先不开始。
4. 当前工作状态以 GitHub Issue 为准；修改/开发应来自具体任务，而非重复创建一套计划。

## v0.1 任务顺序
| Issue | 目标 | 前置 |
|---|---|---|
| [#2](https://github.com/Drunk-Dream/VncHarbor/issues/2) | WPF/MVVM 工程骨架和空主界面，能构建启动并运行测试 | 无 |
| [#3](https://github.com/Drunk-Dream/VncHarbor/issues/3) | 多连接卡片、搜索分组、配置 CRUD 与原子持久化 | #2 |
| [#4](https://github.com/Drunk-Dream/VncHarbor/issues/4) | 凭据按连接 ID 安全存取，支持手动及删除 | #2, #3 |
| [#5](https://github.com/Drunk-Dream/VncHarbor/issues/5) | 外部 TigerVNC 进程、指定地址、合法参数与凭据隔离、会话生命周期 | #2–#4 |
| [#6](https://github.com/Drunk-Dream/VncHarbor/issues/6) | 每条连接最近有效画面；正常退出/断线保留，失败不覆盖 | #3, #5 |
| [#7](https://github.com/Drunk-Dream/VncHarbor/issues/7) | 端到端验收、界面细节、本地打包、运行说明 | #2–#6 |

首选 C# / WPF / MVVM；本机支持时使用 .NET 10 LTS。TigerVNC 由用户独立安装，获取真实程序路径；Windows Graphics Capture 做预览。详见 Issue #4–#6 的安全、场景与验收条件。

## 给 Codex 的第一条指令（复制即可）

> 阅读 AGENTS.md 和 START_HERE.md，查看 GitHub Issue #2 的最新要求。先完成 #2 的工程骨架与最小可运行主界面，运行构建和测试，并记录实际验证结果。不要实现后续 Issue 的功能、提交真实连接信息或启动未经授权的远程连接。完成后总结改动、未验证事项和下一项可开始的任务，由我验收。

后续以 `请完成 Issue #3，先核对依赖及验收条件` 等简短任务分配即可。没有 GitHub CLI 授权时，先按仓库现有资料推进可明确的部分，再请用户提供该 Issue 的缺失内容。
