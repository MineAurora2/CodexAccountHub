# README 海报与截图

六张海报使用当前 WPF 控件，左侧为固定排版的中文标题和说明，右侧为真实界面。账号使用 `example.test`，额度、日期和成功日志均是演示数据，不代表实际账号或真实切换结果。

## 重新生成

需要 Windows、.NET 10 SDK、Python 和 Pillow。在仓库根目录执行：

```powershell
./scripts/generate-readme-posters.ps1
```

脚本运行 `CodexAccountSwitcher.UiChecks --readme` 专用演示入口，使用隔离注册表和内存账号客户端，不访问登录服务、真实账号和用户日志。演示时打开自动切换及恢复开关只用于展示，产品默认值保持关闭。截图夹具记录固定场景数据后关闭窗口并清理隔离注册表。

WPF 在 `windows/artifacts/readme/` 生成真实界面 PNG 和排版海报 PNG；自动切换与会话恢复从实际自动化设置面板分别取完整控件区域，不伪造 UI。再由 Pillow 仅将完整海报 PNG 转为 WebP（质量 92），最终文件为 `assets/readme/` 下的：

| 文件 | 内容 |
| --- | --- |
| `hero.webp` | 首屏概览，当前主页及双周期额度 |
| `automatic-switching.webp` | 自动切换开关、周期、策略、阈值 |
| `session-recovery.webp` | 原会话恢复开关与说明 |
| `message-logs.webp` | 带时间、来源、结果的日志 |
| `account-management.webp` | 搜索、分类、批量整理和登录入口 |
| `usage-and-subscription.webp` | 双周期额度、重置及订阅 |

最终图片为 1800 × 1000；中间文件位于已忽略的构建目录。修改演示场景和排版入口为 `windows/CodexAccountSwitcher.UiChecks/ReadmePosters.cs`。完整界面回归入口不受 `--readme` 模式影响。

## 上游对比依据

README 对比固定于上游 `liuzhao1225/codex-account-switcher` 的提交 [`ac295ff724e19929a7d9411afd5eee3e6110aceb`](https://github.com/liuzhao1225/codex-account-switcher/tree/ac295ff724e19929a7d9411afd5eee3e6110aceb)，核对日期 2026-12-18。

核对该提交的 README、Windows 文件树、`MainWindow.cs`、`NativeSettings.cs`、`App.xaml.cs` 及共享核心模型和控制器。基础账号切换、订阅、双周期用量、提醒、到期 reset、更新及托盘均为上游已有能力；本分支对这些功能的继承与新增扩展分开说明。上游按 Codex / Antigravity 的服务分区不等于本分支自定义标签、分组和批量分类。

更新上游对比时重新核对固定提交及相关实现，不以 README 未提及作为唯一依据。仅更新 README 和海报时不提升应用版本，也不覆盖已发布的 EXE 或更新清单。
