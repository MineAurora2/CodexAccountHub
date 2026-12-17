# README 海报与截图

## 当前 README 海报

README 使用以下三张主题海报，每项功能独占一行。图片基于真实软件界面微渲染，采用暖白、石墨黑与少量暖橙配色；账号、额度、日期、验证码和日志均为演示数据，不代表实际账号或运行结果。

| 海报 | 内容 | 生成提示词 |
| --- | --- | --- |
| [登录与账号管理](../assets/readme/promo-v5-01-login-accounts.png) | 浏览器登录、批量自动登录、搜索分类、额度与订阅 | [提示词](../assets/readme/promo-v5-01-login-accounts.prompt.txt) |
| [2FA 与代理启动](../assets/readme/promo-v5-02-2fa-proxy.png) | 离线验证码、客户端启动、HTTP 代理配置与检测 | [提示词](../assets/readme/promo-v5-02-2fa-proxy.prompt.txt) |
| [自动化与记录](../assets/readme/promo-v5-03-automation-logs.png) | 自动切换、原会话继续、到期前使用 reset、日志 | [提示词](../assets/readme/promo-v5-03-automation-logs.prompt.txt) |

三张图片均为 793 × 1983 PNG，由内置图像生成工具根据实际控件参考图和提示词生成。重新制作时应核对当前界面的控件、名称和功能范围，检查中文、默认开关状态与使用边界，再更新图片引用。

## 旧版 WPF 截图素材

下述脚本生成原有六张截图海报，供界面参考，不再用于 README，也不会重新生成或覆盖上述三张微渲染海报。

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
