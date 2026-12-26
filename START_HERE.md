# VncHarbor 开发入口

VncHarbor 是使用独立 TigerVNC Viewer 的 Windows x64 VNC 连接管理器。产品目标、功能边界与构建方式见 [README](README.md)；项目进度与验收以 [v0.1 总任务 #1](https://github.com/Drunk-Dream/VncHarbor/issues/1) 为准。

## 项目结构

```text
VncHarbor/
├── .github/              # CI、Issue 模板
├── docs/                 # 长期设计/技术规范
│   └── UI_GUIDELINES.md
├── src/
│   ├── VncHarbor.App/    # WPF 界面与 Windows 集成
│   └── VncHarbor.Core/   # 核心模型、契约与业务逻辑
├── tests/
│   ├── VncHarbor.Core.Tests/
│   └── VncHarbor.RfbFixture/ # 独立回环测试专用 peer，不随 ZIP
├── scripts/               # 便携 ZIP 与摘要生成
├── AGENTS.md             # 开发、维护与安全约定
├── README.md             # 产品、构建、使用
├── START_HERE.md         # 贡献入口
├── VncHarbor.slnx        # 解决方案
└── global.json           # SDK 选择
```

应用层由 `App.xaml.cs` 组合核心存储、Windows 凭据、Viewer 会话和预览；`ManagerLifecycle` 集中管理主窗口关闭、托盘与恢复，`ApplicationPreferenceState` 持有单一已生效偏好（主题与关闭行为），通过 Core 的 `ApplicationSettings` 原子保存；`SettingsWindow` 管理 General 与 `ViewerSettingsPage` 两页的草稿和显式保存，应用设置独立于连接目录。Viewer 会话继续由 `ViewerSessions` 管理。

新增目录、测试项目和文档以当前实际需要为准，淘汰的代码和说明及时更新或移除。文档维护规则见 AGENTS.md。

## 开发步骤

1. 阅读 README.md、AGENTS.md 和 [UI 设计规范](docs/UI_GUIDELINES.md)，确认工作树状态。
2. 获取指定 Issue 的正文、依赖、最新讨论及验收条件，例如 `gh issue view 12 --comments`。
3. 从最新目标基线创建任务分支。实现目标范围内的代码和测试，维护相关文档、清理不再使用的实现。
4. 运行 README 中的构建和测试命令，提交对应 PR；Windows CI 验证构建、单元测试、便携 ZIP 解压、实际 WPF 操作及官方 Viewer 样本可用时的独立回环协议测试。验收构建使用 `require_real_viewer`。图标源 `src/VncHarbor.App/Assets/VncHarbor.svg`，保持 SVG、ICO（16/24/32/48/64/128/256）及 256 px PNG 同源，检查浅深底辨识度。
5. PR 记录准确的验证结果、未验证事项及设计取舍。维护者验收后合并并关闭关联 Issue。

## 任务依赖

详细任务、当前状态与验收见 [#1](https://github.com/Drunk-Dream/VncHarbor/issues/1) 和具体 Issue。UI 基线优化 [#12](https://github.com/Drunk-Dream/VncHarbor/issues/12) 依赖已完成的 [#2](https://github.com/Drunk-Dream/VncHarbor/issues/2)，作为 [#3](https://github.com/Drunk-Dream/VncHarbor/issues/3) 界面实现的前置；之后按 Issue 依赖推进 #4、#5、#6、#8、#9，最终 #7 集成验收。[#10 Scoop 接入](https://github.com/Drunk-Dream/VncHarbor/issues/10) 不纳入 v0.1 验收。

## 参考
- [GitHub Issues](https://github.com/Drunk-Dream/VncHarbor/issues)
- [GitHub Actions](https://github.com/Drunk-Dream/VncHarbor/actions)
- [UI 设计规范](docs/UI_GUIDELINES.md)
