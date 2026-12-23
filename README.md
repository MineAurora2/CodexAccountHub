# Codex账号切换器 · Windows

<p align="center">
  <a href="assets/readme/hero-fluent.webp"><img src="assets/readme/hero-fluent.webp" alt="Codex账号切换器：多账号，轻松管理。切换之后，继续专注。" width="100%"></a>
</p>

**管理多个 Codex 账号，低额度自动切换，切换后在原客户端会话中继续。**

基于 [liuzhao1225/codex-account-switcher](https://github.com/liuzhao1225/codex-account-switcher) 开发的 Windows 分支。支持 Windows 10/11 x64，使用原生 WPF 窗口和系统托盘；便携 EXE 自带 .NET、Swift 后台及 Playwright 驱动。

**[下载最新 Windows 便携版](https://github.com/MineAurora2/CodexAccountHub/releases/latest/download/CodexAccountHub-windows-x64.exe)** · [发布记录](https://github.com/MineAurora2/CodexAccountHub/releases) · [SHA-256 校验文件](https://github.com/MineAurora2/CodexAccountHub/releases/latest/download/CodexAccountHub-windows-x64.exe.sha256)

[界面预览](#features) · [相较上游](#upstream-comparison) · [快速开始](#quick-start) · [使用说明](#usage) · [数据与隐私](#privacy) · [开发与文档](#development)

<a name="features"></a>

## 界面预览

<p align="center">
  <a href="assets/readme/switcher-window-preview.webp"><img src="assets/readme/switcher-window-preview.webp" alt="Codex账号切换器主窗口，展示启动按钮和四个演示账号的套餐、双周期额度及重置次数" width="612"></a>
</p>

截图中的账号、额度和日期均为演示数据。

<a name="upstream-comparison"></a>

## 相较上游，增加了什么？

对比基准为上游提交 [`ac295ff`](https://github.com/liuzhao1225/codex-account-switcher/tree/ac295ff724e19929a7d9411afd5eee3e6110aceb)（核对日期：2026-12-18），不代表上游后续版本。核对范围见[对比依据](docs/readme-assets.md#上游对比依据)。

| 能力 | 上游基准 | 本 Windows 分支 |
| --- | --- | --- |
| 基础账号登录与切换 | 浏览器登录、登记当前账号、手动切换、身份核验与失败回滚 | **继承** Codex 基础流程，并接入自动切换与会话恢复 |
| 双周期额度与订阅 | 5 小时 / 每周额度、重置时间、订阅有效期与续费状态 | **继承并扩展**：精简双周期视图、自动套餐标签 |
| 低额度提醒与到期 reset | 可配置低额度通知、到期前自动使用 reset | **继承**；提醒、reset 与新增的自动切换分别配置 |
| [低额度自动切换](docs/automatic-account-switching.md) | 未提供自动选取并切换账号 | **新增**额度优先、重置时间优先、顺序模式；独立周期与阈值、候选复查、失败退避 |
| [切换后继续原会话](docs/desktop-session-recovery.md) | 切换时关闭并重新打开客户端 | **新增**恢复运行中或因额度耗尽暂停的客户端会话，在原会话发送继续指令并确认执行；手动和自动切换均可使用 |
| [消息与日志](docs/message-logs.md) | 本地自动 reset 日志 | **扩展**为独立日志页，集中查看通知、切换、恢复、代理、更新和批量登录记录 |
| [批量自动登录](docs/usage.md#批量自动登录) | 单次浏览器登录 | **新增**逐行导入、2FA、自动重试、人工验证暂停、跳过和取消 |
| [账号整理](docs/usage.md#账号管理搜索与分类) | 备注、拖动排序、按服务类型分区 | **新增**自定义标签与分组、多字段搜索、组合筛选和批量分类 |
| 主页显示 | 常规账号列表 | **新增**完整 / 精简模式切换，重启后保留显示偏好 |
| [代理与客户端启动](docs/usage.md#代理与客户端启动) | 未提供本分支的独立代理配置入口 | **新增**HTTP 代理配置与检测、正常启动和代理启动；启动按钮不更改账号 |
| Windows 桌面体验 | 原生窗口、托盘、更新入口 | **扩展**离线 2FA、窗口置顶、集中信息通知和后台刷新稳定性 |
| 支持范围 | macOS、Windows；Codex 与 Antigravity；多语言 | **仅维护 Windows Codex**，简体中文 |

<a name="quick-start"></a>

## 快速开始

1. **下载并运行。** 获取上方便携 EXE；升级时先从托盘菜单退出旧版，再运行新版，账号和设置会沿用。
2. **添加账号。** 打开「管理账号」，通过浏览器登录、登记当前已登录账号，或使用批量自动登录。
3. **手动切换。** 在主页选择目标账号并确认，软件关闭客户端、保存当前凭据、核验目标账号后重新启动客户端。
4. **按需开启自动化。** 在「设置 → 自动化」开启「低额度自动切换账号」；想在切换后继续任务，再开启「切换账号后自动继续客户端会话」。**两个开关独立，默认均关闭。**
5. **查看结果。** 在「设置 → 日志」查看切换、恢复与通知记录。关闭主窗口会隐藏到托盘，右键托盘图标可退出。

> [!IMPORTANT]
> 切换会结束 Codex 客户端及其子进程，正在执行的命令和未保存状态可能丢失。会话恢复会利用已保存上下文和磁盘文件继续工作，无法接回已经终止的进程。核验或提交失败时，软件会尝试恢复原凭据。

默认启用 HTTP 代理 `http://127.0.0.1:7890`。没有使用该代理时，先到「设置 → 网络代理」修改或关闭，并保存重启。批量自动登录需要本机安装 Edge 或 Chrome。

<a name="usage"></a>

## 使用说明

[完整使用指南](docs/usage.md) · [自动切换规则](docs/automatic-account-switching.md) · [会话恢复边界](docs/desktop-session-recovery.md) · [日志说明](docs/message-logs.md)

「管理账号 → 批量自动登录」的每行导入格式：

```text
账号----密码----2FA密钥
账号----密码----2FA密钥----取件URL
账号----密码----2FA密钥----取件URL----取件码
```

扩展格式中的取件 URL 和后面的取件码当前会被忽略，仍使用前三项完成登录；旧的三字段格式继续可用。
每次自动登录尝试（包括重试）都会新开来宾身份窗口，结束后关闭并清理临时浏览器资料。

> [!IMPORTANT]
> 批量导入成功后，邮箱、密码和 2FA 密钥会以**未加密 JSON**保存到账号目录的 `login.json`。文件仅授予当前 Windows 用户访问权限，但这不等于加密；只导入你愿意按此方式保存在本机的登录资料。

<a name="privacy"></a>

## 数据与隐私

账号和配置保存在本机，切换器与 Codex 应使用同一个 `CODEX_HOME`。本项目是独立开源工具，与 OpenAI 无隶属或背书关系。

| 内容 | 默认位置 |
| --- | --- |
| 切换器数据、设置与账号清单 | `%LOCALAPPDATA%\Codex Account Switcher\` |
| 各账号凭据与批量登录资料 | 数据目录下的 `accounts\<账号标识>\`，分别为 `auth.json`、`login.json` |
| 当前 Codex 凭据 | `%USERPROFILE%\.codex\auth.json`，或 `CODEX_HOME` 下的 `auth.json` |
| 消息 / 自动 reset 日志 | 数据目录下的 `messages.jsonl` / `auto-reset.jsonl` |

凭据和登录资料采用当前用户专属 Windows 文件权限；移除账号会删除其本地资料。日志可能包含账号名称、邮箱和操作结果，分享前请检查。更多保存位置与目录配置见[数据与本地资料](docs/usage.md#数据与本地资料)。

<a name="development"></a>

## 开发与文档

WPF 负责界面、托盘和 Windows 适配，Swift 后台负责账号、额度、订阅及切换。开发需 .NET 10 SDK、Swift 6.2+、C++ 工具链及 Windows SDK；运行便携版无需安装这些 SDK。

[文档索引](docs/README.md) · [Windows 开发与构建](windows/README.md) · [发布流程](docs/windows-releases.md)

## 来源与许可

感谢原作者 Zhao Liu（liuzhao1225）及上游贡献者。保留原项目版权声明，采用 [MIT 许可证](LICENSE)；[第三方运行时许可](windows/licenses/README.md) 随包提供。
