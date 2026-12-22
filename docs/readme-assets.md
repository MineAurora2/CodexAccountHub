# README 海报与截图

## 当前 README 海报

README 仅使用一张带项目 Logo 的精炼功能总览图，放在首页顶部，合并原首页横幅和三张功能长图。整体参考微软 Fluent：冷白底色、微软蓝强调、浅蓝几何图形和扁平插画。

总览分为六项：多账号管理、额度与订阅、低额度自动切换、原会话继续、离线 2FA 与代理、自动 reset 与日志。每项仅保留一个标题、一句短说明和概念插画。图片没有页码和底部标注，不出现“功能概念图”“演示数据”或“Windows 10 / 11”等图内文字。

当前宣传图不包含软件实际界面、截图、重绘界面或模拟界面。不要出现窗口、按钮、输入框、开关、下拉框、账号列表、额度进度条、验证码面板或日志表格。使用用户、文件夹、标签、时钟、文档、连接路径等概念插画表达功能；流程中的文字是说明性标注，不是交互控件。

| 海报 | 内容 | 生成提示词 |
| --- | --- | --- |
| [功能总览](../assets/readme/overview-fluent.webp) | 项目 Logo 与六项核心功能 | [提示词](../assets/readme/overview-fluent.prompt.txt) |

使用内置图像生成工具制作，最终以 WebP 存放在仓库中。使用现有的 [项目 Logo](../assets/account-switcher-logo.png)，不改动应用图标。功能文案以当前软件和功能文档为依据，不向生成工具提供软件界面参考图。

总览采用方形构图，以两列三行展示功能，兼顾信息密度与 GitHub 内容栏中的可读性。PNG 生成结果转成质量 94 的 WebP，不额外放大或改变图片内容。README 不再引用多张长图。

当前图片为 1254 × 1254，文件约 145 KiB。在 800 像素内容栏中显示为 800 × 800；375 像素视口下随内容栏缩为 343 × 343，没有横向溢出。

总览图使用 `width="100%"`，保留自然宽高比，不设固定高度或溢出内容栏的像素宽度，并链接到原图。重新制作时应检查在约 800 像素内容栏中的可读性，以及手机宽度下的横向溢出情况。

使用本地浏览器预览核对 800 像素内容栏和 375 像素视口，检查图片完整加载、保持比例且没有横向溢出。该预览验证图片排版，不代表已发布到 GitHub。

重新制作时核对中文、默认开关状态与功能边界，尤其是自动切换、自动继续会话与自动 reset 均默认关闭。会话恢复支持运行中或因额度耗尽暂停的客户端会话，无法接回已终止的进程。

## 旧版 WPF 截图素材

下述脚本生成原有六张截图海报，供界面参考，不再用于 README，也不会重新生成或覆盖当前 Fluent 功能总览图。

需要 Windows、.NET 10 SDK、Python 和 Pillow。在仓库根目录执行：

```powershell
./scripts/generate-readme-posters.ps1
```

脚本运行 `CodexAccountSwitcher.UiChecks --readme` 专用演示入口，使用隔离注册表和内存账号客户端，不访问登录服务、真实账号和用户日志。演示时打开自动切换及恢复开关只用于展示，产品默认值保持关闭。截图夹具记录固定场景数据后关闭窗口并清理隔离注册表。

若常规构建输出被运行中的检查程序占用，可以使用隔离构建目录：

```powershell
dotnet run --project windows/CodexAccountSwitcher.UiChecks -c Release --artifacts-path windows/artifacts/readme-fluent-build -- --readme windows/artifacts/readme-fluent
```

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
