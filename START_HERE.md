# VncHarbor：本地 Codex 开发入口

首版目标：Windows x64 便携 ZIP 连接管理器，简洁美观的 Fluent 卡片/列表界面；单层分组、收藏、搜索、可选密码保存、独立 TigerVNC 会话切换、最近有效桌面缩略图、可选 Viewer 管理和系统托盘。在初版完成并经所有者验收前保持仓库私密。

## 角色与协作
所有者与 Dot 确定需求；Dot 维护任务、验收标准、答疑与交接；所有者手动启动本地 Codex，Codex 按指定 Issue 开发、测试和提交。无需所有者再次向 Codex 转述需求。Codex 有问题时在对应 Issue 留言 `[待确认]`，完成时留言 `[交付]`；详见 AGENTS.md。GitHub 留言是异步沟通记录，不会自行启动 Codex；Dot 可以读取和维护，必要决策由所有者确认。

## 先读什么
1. 阅读根目录 AGENTS.md、README.md，检查当前工作树（已有修改先保留）。
2. 阅读 [v0.1 父任务 #1](https://github.com/Drunk-Dream/VncHarbor/issues/1)。
3. 获取当前指定 Issue 正文和最新留言。例如 `gh issue view 2 --repo Drunk-Dream/VncHarbor --comments`。依赖未完成的任务先不开始。
4. 当前要求与执行状态以 GitHub Issue 为准；不需要重复建立独立计划或在聊天中复制需求。

## v0.1 任务顺序

| Issue | 目标 | 前置 |
|---|---|---|
| [#2](https://github.com/Drunk-Dream/VncHarbor/issues/2) | WPF/MVVM 骨架、Fluent 空主界面、主题基础 | 无 |
| [#3](https://github.com/Drunk-Dream/VncHarbor/issues/3) | 卡片/列表、分组收藏、搜索排序、编辑与配置持久化 | #2 |
| [#4](https://github.com/Drunk-Dream/VncHarbor/issues/4) | 用户选择保存密码、安全存取与删除 | #2, #3 |
| [#5](https://github.com/Drunk-Dream/VncHarbor/issues/5) | Viewer 启动、独立高级参数、单卡单会话与激活 | #2–#4 |
| [#6](https://github.com/Drunk-Dream/VncHarbor/issues/6) | 最近有效缩略图、低频更新、退出保留 | #3, #5 |
| [#8](https://github.com/Drunk-Dream/VncHarbor/issues/8) | 默认不安装，可选官方 Viewer 下载/管理 | #2, #5 |
| [#9](https://github.com/Drunk-Dream/VncHarbor/issues/9) | 直接退出/托盘、会话重启识别 | #2, #3, #5 |
| [#7](https://github.com/Drunk-Dream/VncHarbor/issues/7) | 集成验收与 x64 便携 ZIP | #2–#6, #8, #9 |

[#10 Scoop 接入](https://github.com/Drunk-Dream/VncHarbor/issues/10) 为后续 Backlog，不纳入首版验收。待 v0.1 完成、公开发布获用户批准以及个人 bucket 获授权才开始。

首选 C# / WPF / MVVM；本机支持时使用 .NET 10 LTS。Viewer 作为独立进程；应用 ZIP 不捆绑、不自动安装第三方 Viewer。Windows Graphics Capture 做预览。详见各 Issue。

## 所有者手动启动 Codex：第一条指令（复制即可）

> 阅读 AGENTS.md 和 START_HERE.md，获取 GitHub Issue #2 的最新正文和讨论。只执行 #2，核对依赖和现有工作树，按验收条件完成开发及测试。将进度、实际验证结果、分支/提交和待确认问题记录到对应 Issue 中，完成后停止，等待验收及下一项任务。

先将仓库拉取到本地（初次 `git clone https://github.com/Drunk-Dream/VncHarbor.git`；已克隆则确认工作树状态后更新当前分支），在本地仓库目录打开 Codex。之后所有者收到 Dot 的下一项指令时，只需将类似 `请按 AGENTS.md 执行 Issue #3，先核对最新讨论及依赖，交付后停止。` 的指令复制给 Codex。没有 GitHub CLI 授权时，先按已知内容推进并报告需要的 Issue 内容；不自行切换账号。
