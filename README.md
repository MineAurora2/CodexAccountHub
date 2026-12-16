# CodexAccountHub

上游项目：https://github.com/liuzhao1225/codex-account-switcher

一款用于 Windows 10/11 的 Codex 多账号管理工具，提供原生 WPF 窗口、系统托盘和 HTTP 代理支持。账号资料保存在本机，可通过浏览器添加账号、登记当前登录、查看用量和切换账号。

## 功能

- **账号管理**：添加浏览器登录、登记当前账号、设置备注、拖动排序，以及移除未激活账号。
- **多标签与分组**：每个账号可设置多个标签和一个分组，提供 10 个内置标签，支持管理自定义标签与分组。
- **搜索与筛选**：按邮箱、名称、备注、标签或分组搜索，组合分组与标签条件，支持多标签任意匹配或全部匹配。
- **排序与批量管理**：按手动顺序、名称、最近使用或周剩余额度排序，批量追加/移除标签、移动分组。
- **账号切换**：确认后关闭 Codex 客户端及其子进程，保存当前凭据，写入并核验目标账号，再重新启动客户端。核验或提交失败时尝试恢复原凭据。
- **用量与订阅**：显示每周用量、可选的 5 小时用量、重置时间、剩余重置次数和订阅信息；支持托盘百分比与低额度提醒。
- **到期重置自动化**：可选地在重置额度到期前检查并使用额度，记录本地执行日志。
- **网络代理**：默认启用 `http://127.0.0.1:7890`，覆盖软件更新、订阅查询、后台进程、登录浏览器和由本工具启动的 Codex 客户端。
- **独立启动**：主页提供“通过代理启动 Codex”按钮，无需切换账号。
- **便携运行**：正式打包的 EXE 包含 .NET 与 Swift 后台运行时，用户无需安装开发 SDK。

自动更新从本仓库 [Releases](https://github.com/MineAurora2/CodexAccountHub/releases) 获取签名清单。程序显示名称和发布文件均为 CodexAccountHub；为兼容已有账号，数据目录继续使用原路径。

## 运行

1. 获取自行构建的 `CodexAccountHub-windows-x64.exe`，退出旧版账号切换器后运行。
2. 在“管理账号”中添加账号，或登记当前 Codex 登录。
3. 在主页选择目标账号，确认后完成切换。
4. 关闭窗口会隐藏到系统托盘；右键托盘图标可退出软件。

切换会强制结束 Codex 客户端及其子进程，正在运行的任务会中断，未保存内容可能丢失，请先完成或停止任务。独立启动按钮不会更换账号；已有 Codex 客户端需要先退出，新的代理参数才会生效。

## 标签、分组与筛选

在“管理账号”中点击账号的编辑按钮，进入“编辑账号资料”，可以统一修改备注、勾选多个标签和选择一个分组，点击“保存资料”后生效。添加新账号后也可以通过此入口设置分类。

内置标签共 10 个：`降智`、`满血`、`plus`、`pro-10x`、`pro-20x`、`pro-50x`、`日抛`、`试用`、`Business-标准`、`Business-高阶`。这些标签由用户手动设置，不根据订阅查询结果自动添加或修改；一个账号可以自由组合多个标签。

通过“管理账号 → 标签与分组管理”新增自定义标签、分组，或对其改名、删除。内置标签保留，不能改名或删除。名称不能为空，同类名称不区分大小写且不能重复。删除标签会解除账号与该标签的关联；删除分组后，其中账号移回“未分组”，账号本身仍然保留。删除前会提示影响的账号数量。

首页和管理页均提供搜索框，以及可展开的“筛选与排序”：

- 搜索覆盖显示名、邮箱、备注、标签名和分组名，忽略大小写及搜索词首尾空白。
- 分组可选择全部分组、未分组或指定分组；标签可多选，也可只查看无标签账号。
- 多标签默认匹配任意一个；勾选“包含全部选中标签”后，账号必须包含全部所选标签。搜索、分组和标签条件同时生效。
- 排序支持手动顺序、名称升序、最近使用优先、周剩余额度从高到低；未知时间或额度排在最后。
- 列表显示匹配数量与账号总数；“清除条件”恢复全部账号和手动顺序。仅在没有搜索及筛选、使用手动顺序且退出批量模式时，管理页允许拖动调整账号顺序。

批量管理时，点击“批量操作”，勾选账号或“全选当前结果”，再点击“设置所选账号”。可以追加所选标签、移除所选标签，或移动至所选分组；选择“未分组”可清除分组归属。标签追加不会覆盖已有标签，移除不会影响其他标签。操作仅影响明确勾选的账号，不会更改账号凭据。

修改搜索或筛选条件会清空批量选择，修改排序会保留选择；批量操作成功后清空选择。页面切换和后台刷新保留搜索、筛选与排序，应用重启后恢复全部账号和手动顺序。

## 代理设置

打开“设置 → 网络代理”，填写 HTTP 代理地址，点击“测试代理”检查能否通过代理访问 ChatGPT。修改后点击“保存并重启软件”，配置会在重启后生效。

默认配置为：

```text
http://127.0.0.1:7890
```

代理软件需要提前运行。支持不含用户名、密码和路径的 HTTP 代理地址。代理不可用时不会静默改为直连；切换前会检查代理端口，避免在代理不可用时先关闭客户端、改写账号。

客户端采用 `--proxy-server`、`--proxy-bypass-list`、`--disable-quic` 启动参数，后台进程继承代理环境变量；本机回调与进程通信保留本地连接。登录使用 Edge 或 Chrome 的独立浏览器配置目录，避免已有浏览器进程忽略代理参数。实现方式参考 [codex-app-proxy](https://github.com/leisair/codex-app-proxy)。

代理设置不修改 Windows 系统代理，也不创建 TUN。独立启动的其他客户端，以及 Codex 中自行执行且不读取代理环境变量的第三方工具，需要单独配置代理。

## 数据与隐私

| 内容 | 默认位置 |
| --- | --- |
| 账号、设置、用量缓存和代理配置 | `%LOCALAPPDATA%\Codex Account Switcher\` |
| 各账号凭据 | 数据目录中的 `accounts\<账号标识>\auth.json` |
| 当前 Codex 凭据 | `%USERPROFILE%\.codex\auth.json`，设置 `CODEX_HOME` 时使用该目录 |
| 登录浏览器配置 | 数据目录中的 `proxy-browser\` |
| 后台运行时缓存 | `%LOCALAPPDATA%\Codex Account Switcher Runtime\` |

标签、分组定义及账号分类关联随账号资料保存在本机数据目录的 `accounts.json` 中。旧版账号升级后默认无标签、未分组；重新登录与更新凭据保留已有分类。

账号凭据使用当前用户专属的 Windows 文件权限。凭据写入使用同目录临时文件、刷新和原子替换，拒绝凭据路径中的符号链接与目录联接。界面与后台通信不传递登录凭据。切换器和 Codex 客户端应使用相同的 `CODEX_HOME`。

## 开发与构建

开发环境需要 Windows x64、.NET 10 SDK、Swift 6.2 或更高版本，以及 Swift 所需的 C++ 工具链与 Windows SDK。脚本测试需要 Node.js；重新生成图标需要 Python 和 Pillow。

在项目根目录执行：

```powershell
dotnet build windows/CodexAccountSwitcher -c Release
swift build --build-system native -c release --product SwitcherHost
$bin = swift build --build-system native -c release --show-bin-path
$env:CODEX_SWITCHER_HOST_PATH = Join-Path $bin 'SwitcherHost.exe'
dotnet run --project windows/CodexAccountSwitcher -c Release
```

构建包含全部运行时的便携 EXE：

```powershell
./scripts/package-windows.ps1
```

输出位于 `windows/artifacts/`，包含 EXE 与 SHA-256 校验文件。自定义工具链时可传入 `-Dotnet`、`-Swift` 和 `-SwiftRuntimeDirectory` 参数。

## 测试

```powershell
./scripts/run-tests.ps1
```

测试脚本会构建模拟后台与桌面进程，运行 Swift 核心测试、发布脚本测试、后台集成、代理路由、更新和界面检查。默认使用虚构账号和临时目录，不切换真实账号。

单独测试本机的 `http://127.0.0.1:7890`：

```powershell
dotnet run --project windows/CodexAccountSwitcher.Checks -c Release -- proxy --live
```

## 项目结构

```text
windows/                  Windows 界面、托盘、系统适配、更新和检查程序
Sources/SwitcherCore/     账号存储、切换、用量、订阅、后台通信和自动化
Sources/SwitcherHost/     供 Windows 界面调用的 Swift 后台程序
Sources/SwitcherPlatform/ Windows 文件权限、原子写入和进程操作
Tests/SwitcherCoreTests/  Swift 核心测试
scripts/                  Windows 打包、测试、更新源与发布校验
assets/                   Windows 图标所用的源图片
.github/workflows/        Windows 检查、发布和更新源部署
```

本仓库仅保留 Windows 客户端。Swift 核心是 Windows 客户端的必要后台组件。

## 文档与许可

- [文档索引](docs/README.md)
- [Windows 开发说明](windows/README.md)
- [系统设计](docs/system-design.md)
- [界面与后台协议](docs/shared-core.md)
- [测试说明](docs/testing.md)
- [Windows 发布流程](docs/windows-releases.md)

项目采用 [MIT 许可证](LICENSE)。原项目作者为 liuzhao1225；第三方运行时许可见 [许可说明](windows/licenses/README.md)。
