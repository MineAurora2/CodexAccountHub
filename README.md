# Codex账号切换器

![Codex账号切换器 主界面海报：多账号，轻松切换](assets/readme/hero.webp)

海报基于当前 Windows 客户端界面制作，账号、用量和订阅日期均为测试数据。

本项目为上游项目为 liuzhao1225 的 [codex-account-switcher](https://github.com/liuzhao1225/codex-account-switcher) 修改而来。

**在一个窗口管理多个 Codex 账号，查看额度、订阅和重置时间。**

Codex账号切换器 适用于 **Windows 10/11 x64**，提供原生窗口、系统托盘和 HTTP 代理。账号资料保存在本机，便携 EXE 自带 .NET 与 Swift 后台运行时，下载后即可运行。

**[下载 Windows x64 便携版](https://github.com/MineAurora2/CodexAccountHub/releases/latest/download/CodexAccountHub-windows-x64.exe)** · [发布记录与校验文件](https://github.com/MineAurora2/CodexAccountHub/releases)

下方功能按当前仓库源码编写。下载版的功能以对应版本的发布说明为准。

[快速开始](#quick-start) · [功能亮点](#features) · [使用细节](#usage) · [数据与隐私](#privacy) · [开发与许可](#development)

<a name="quick-start"></a>

## 快速开始

1. **运行程序。** 下载 `CodexAccountHub-windows-x64.exe`。升级时先从托盘菜单退出旧版，再运行新版。
2. **添加账号。** 打开「管理账号」，可通过浏览器登录，或登记当前已登录的 Codex 账号。
3. **切换账号。** 在主页选择目标账号并确认。软件会关闭 Codex 客户端及其子进程，保存当前凭据，核验目标账号后重新启动客户端。

> [!IMPORTANT]
> 切换会中断正在运行的 Codex 任务，未保存的内容可能丢失。请先完成或停止任务。核验或提交失败时，软件会尝试恢复原凭据。

在「设置 → 自动化」中可开启 **「切换账号后自动继续客户端会话」**，默认关闭。开启后，切换器先记录正在运行的 Codex 客户端会话，切换成功并重新启动客户端后，再在这些原会话中发送继续指令。已完成、手动停止和历史残留会话会跳过；恢复结果记录在「设置 → 日志」。详见[客户端会话自动恢复](docs/desktop-session-recovery.md)。

同一页面可开启 **「低额度自动切换账号」**。默认按 5 小时额度判断，剩余 ≤5% 时切换，候选须 >5%；可选择周额度、0～99% 阈值，以及「额度优先 / 重置时间优先 / 顺序模式」。缺少 5 小时数据时回退到周额度；有 5 小时额度但周剩余 <1% 的账号会跳过。客户端运行时每分钟检测，找不到可用账号时发送 Windows 通知。详见[低额度自动切换](docs/automatic-account-switching.md)。

**「设置 → 日志」** 集中显示通知、自动切换、会话恢复、代理、更新、操作错误、批量登录及自动 reset 记录，支持本机保存和刷新，主页直接显示账号列表。所有 Windows 通知统一使用信息图标 ℹ。详见[消息与日志](docs/message-logs.md)。

关闭窗口后，软件会隐藏到系统托盘。右键托盘图标即可退出。

在「设置 → 通用」中开启「窗口置顶」，可让切换器窗口保持在其他普通窗口上方。默认关闭，修改后立即生效，并在下次启动时恢复。

<a name="features"></a>

## 功能亮点

### 账号管理

![账号管理界面海报：搜索、标签与分组、批量操作和登录入口](assets/readme/account-management.webp)

为账号添加备注、设置多个标签并归入一个分组。可以按邮箱、名称、备注、标签或分组搜索，按最近使用或周剩余额度排序，也可以批量追加标签、移除标签或移动分组。管理页支持手动拖动排序和移除未激活的账号。

### 用量与订阅

![用量与订阅界面海报：套餐标签、5 小时用量、每周用量和重置时间](assets/readme/usage-and-subscription.webp)

在主页查看每周用量、5 小时用量、重置时间、剩余重置次数和订阅信息。托盘可显示用量百分比并提供低额度提醒。开启到期重置后，软件会在重置额度到期前检查并使用可用额度，将结果写入本地日志。

点击主页右上角、搜索图标右侧的列表图标，可切换精简显示：每个账号仅显示套餐、邮箱，以及 5 小时和 7 天的剩余百分比与各自的重置时间，隐藏头像、进度条和其他详情。有备注时悬停邮箱即可查看。软件会记住显示模式，账号管理页仍保留完整信息。

主页和管理页会在邮箱旁显示从订阅信息查询到的套餐，如 `free`、`plus`、`pro`。首次查询前显示「待同步」，首次查询失败显示「未知」。已有套餐刷新失败时保留上次结果，悬停可查看状态。手动分类标签独立管理。

<a name="usage"></a>

## 使用细节

### 批量自动登录

在「管理账号 → 批量自动登录」中按每行 `账号----密码----2FA密钥` 粘贴，确认解析预览后，软件会依次通过官方登录页面添加账号。支持行尾反斜杠、跳过、取消和逐条查看结果。遇到人工验证时会保留浏览器，验证完成后自动继续。成功添加的账号会出现在列表中，当前已登录账号保持原样。

窗口内可设置自动重试次数，默认 **3 次**，可选 0～10 次。次数指首次失败后的额外重试，因此默认每个账号最多尝试 4 次；选 0 关闭自动重试。登录未完成、超时或后台连接中断等失败会间隔 2 秒重试，成功后立即处理下一账号。密码、2FA、封禁、身份不匹配和重复账号不自动重试；限流或网络、代理故障仍暂停队列。运行期间设置锁定，跳过和取消也可中断重试等待。

> [!IMPORTANT]
> 导入成功后，密码和 2FA 密钥会以**未加密 JSON**保存在对应账号的 `login.json` 中。文件仅授予当前 Windows 用户访问权限。详情见[数据与隐私](#privacy)。

<details>
<summary>浏览器、队列暂停与错误处理</summary>

- 优先使用已安装的 Edge，其次使用 Chrome。每次尝试使用独立临时浏览器资料，单次登录时限 10 分钟，凭据仅自动填入受支持的官方认证域名。邮件验证码、图片验证码和未知登录步骤交由用户处理。
- 限流或网络、代理故障会暂停队列，排除故障后点击「继续检查」处理下一个账号。2FA 码有效期剩余不足 5 秒时会等待下一周期。明确验证失败时，最多在下一周期重试一次。
- 逐条结果区分密码错误、2FA 错误、明确停用或封禁、人工验证、限流、网络故障、超时和身份不匹配。普通登录失败和 HTTP 403 会按实际错误报告，只有明确的停用或封禁才标记为此类状态。
- Codex 后台会确认登录结果并核对返回身份与保存的凭据。页面跳转中断或加载超时后，仍会继续检查登录结果。浏览器提前关闭或自动化中断时，最多再等待 10 秒确认后台结果。浏览器启动失败和代理连接失败各有对应提示。

</details>

### 标签、分组与批量操作

在管理页选择「编辑账号资料」，可一并保存备注、标签和分组。通过「标签与分组管理」可新增、改名或删除自定义分类。

<details>
<summary>内置标签、筛选规则与批量操作</summary>

- 内置标签共 4 个：`降智`、`满血`、`日抛`、`试用`。内置标签固定，由用户手动添加。升级后会自动删除旧版的 `plus`、`pro-10x`、`pro-20x`、`pro-50x`、`Business-标准`、`Business-高阶` 内置标签，并解除账号与这些标签的关联；保留标签的关联和同名自定义标签不受影响。自定义标签和分组名称须非空，同类名称按忽略大小写的方式判重。删除自定义分类前会显示受影响的账号数。删除标签会解除关联，删除分组会将账号移回「未分组」。
- 主页点击「管理账号」旁的放大镜可展开搜索。收起后条件仍然生效，图标会高亮。搜索忽略大小写及首尾空白，可与分组和标签筛选叠加。分组可选全部、未分组或指定分组。标签默认匹配任意一个，可改成包含全部所选标签，也可只显示无标签账号。
- 列表显示匹配数量和总数。排序支持手动、名称升序、最近使用优先和周剩余额度从高到低，未知值排在最后。「清除条件」恢复全部账号和手动顺序。清除搜索和筛选、切到手动顺序并退出批量模式后，即可在管理页拖动排序。
- 点击「批量操作」，手动勾选或「全选当前结果」，再点击「设置所选账号」。追加和移除标签仅处理所选标签，移动到「未分组」会清除所选账号的分组。批量操作只处理已勾选账号的分类。更改搜索或筛选及操作成功后会清空选择，更改排序会保留选择。
- 页面切换及后台刷新会保留搜索、筛选、排序和搜索区域的展开状态。重启后恢复全部账号、手动顺序，并收起主页搜索区域。

</details>

### 代理、启动与离线 2FA

- **独立启动 Codex。** 主页可选择「正常启动 Codex」或「通过代理启动 Codex」，当前账号保持原样。正常启动按 Windows 默认方式打开，可使用系统代理。系统复用现有进程时，会沿用该进程的网络方式。需要应用新的代理参数时，先退出现有 Codex 客户端。
- **HTTP 代理。** 默认启用 `http://127.0.0.1:7890`，供更新、订阅查询、后台进程、登录浏览器和代理方式启动的 Codex 使用。「设置 → 网络代理」可测试连接，保存并重启后应用配置。每次实际启动都会异步检测已启用的代理能否连接 ChatGPT，结果记录在日志页。检测期间可继续管理账号，代理关闭时跳过检测，连接失败时保留代理设置。
- **离线 2FA。** 主页的「2FA」工具接受 Base32 密钥，按本机系统时间离线生成六位验证码，显示 30 秒倒计时并支持复制。密钥只在该窗口内使用，关闭即清空。批量登录导入的密钥按其独立的保存规则处理。

软件使用简体中文，升级时沿用已有账号资料和其他设置。首次运行默认显示 5 小时用量，并开启登录 Windows 后自启，手动关闭后会记住该选择。

<a name="privacy"></a>

## 数据与隐私

| 内容 | 默认位置 |
| --- | --- |
| 应用数据目录 | `%LOCALAPPDATA%\Codex Account Switcher\` |
| 账号清单及标签、分组和关联 | 数据目录中的 `accounts.json` |
| 设置、用量缓存与代理配置 | 应用数据目录 |
| 消息日志 | 应用数据目录中的 `messages.jsonl` |
| 自动 reset 执行与检查点记录 | 应用数据目录中的 `auto-reset.jsonl` |
| 各账号登录凭据 | 数据目录中的 `accounts\<账号标识>\auth.json` |
| 批量登录成功后的邮箱、明文密码与 2FA 密钥 | 数据目录中的 `accounts\<账号标识>\login.json` |
| 当前 Codex 凭据 | `%USERPROFILE%\.codex\auth.json`，设置 `CODEX_HOME` 后使用该目录下的 `auth.json` |
| 登录浏览器配置 | 数据目录中的 `proxy-browser\` |
| 后台运行时缓存 | `%LOCALAPPDATA%\Codex Account Switcher Runtime\` |

账号凭据和 `login.json` 使用当前用户专属的 Windows 文件权限。凭据写入使用同目录临时文件、刷新和原子替换，并拒绝凭据路径中的符号链接与目录联接。切换器与 Codex 客户端应使用同一个 `CODEX_HOME`。原有账号升级后默认无标签、未分组，重新登录和更新凭据会保留后续设置的分类。

`login.json` 随账号移除一起删除。保存失败会显示「账号已添加，登录资料保存失败」。批量登录仅保存成功行的登录资料，预览和结果隐藏密码与密钥。批量登录只在手动发起时运行，界面与后台通信不传递登录凭据，应用也不记录浏览器跟踪、网页正文或截图。

<a name="development"></a>

## 开发与许可

WPF 前端负责界面、托盘和 Windows 系统交互，Swift 后台负责账号存储、用量、订阅和切换。仓库维护 Windows 客户端。开发环境需要 Windows x64、.NET 10 SDK、Swift 6.2 或更高版本，以及对应的 C++ 工具链和 Windows SDK。脚本测试需要 Node.js，重新生成应用图标需要 Python 和 Pillow。

<details>
<summary>本地运行、打包与测试命令</summary>

在仓库根目录执行以下命令构建和运行开发版。

```powershell
dotnet build windows/CodexAccountSwitcher -c Release
swift build --build-system native -c release --product SwitcherHost
$bin = swift build --build-system native -c release --show-bin-path
$env:CODEX_SWITCHER_HOST_PATH = Join-Path $bin 'SwitcherHost.exe'
dotnet run --project windows/CodexAccountSwitcher -c Release
```

构建自带运行时的便携 EXE，产物与 SHA-256 校验文件位于 `windows/artifacts/`。自定义工具链可传 `-Dotnet`、`-Swift` 和 `-SwiftRuntimeDirectory`。

```powershell
./scripts/package-windows.ps1
```

运行 Swift 核心、发布脚本、后台集成、代理、更新和界面检查。默认使用虚构账号与临时目录。

```powershell
./scripts/run-tests.ps1
```

单独检测本机的 `http://127.0.0.1:7890`。

```powershell
dotnet run --project windows/CodexAccountSwitcher.Checks -c Release -- proxy --live
```

</details>

<details>
<summary>项目结构</summary>

```text
windows/                  WPF 界面、托盘、系统适配、更新和检查程序
Sources/SwitcherCore/     账号存储、切换、用量、订阅、后台通信和自动化
Sources/SwitcherHost/     供 Windows 界面调用的 Swift 后台程序
Sources/SwitcherPlatform/ Windows 文件权限、原子写入和进程操作
Tests/SwitcherCoreTests/  Swift 核心测试
scripts/                  Windows 打包、测试、更新源与发布校验
assets/                   应用图标源文件和 README 海报
```

</details>

- [文档索引](docs/README.md) · [Windows 开发说明](windows/README.md) · [系统设计](docs/system-design.md) · [界面与后台协议](docs/shared-core.md)
- [测试说明](docs/testing.md) · [Windows 发布流程](docs/windows-releases.md) · [第三方运行时许可](windows/licenses/README.md)

本项目采用 [MIT 许可证](LICENSE)。
