# Windows 客户端开发说明

本项目仅维护 Windows 10/11 x64 客户端。WPF 界面负责展示、托盘和系统交互；Swift 后台负责账号、用量、订阅与切换逻辑。

## 本地运行

先安装 .NET 10 SDK、Swift 工具链及对应的 C++ 和 Windows SDK，然后在项目根目录执行：

```powershell
swift build --build-system native -c release --product SwitcherHost
$bin = swift build --build-system native -c release --show-bin-path
$env:CODEX_SWITCHER_HOST_PATH = Join-Path $bin 'SwitcherHost.exe'
dotnet run --project windows/CodexAccountSwitcher -c Release
```

开发时可通过 `CODEX_SWITCHER_DATA_HOME` 指定独立数据目录，通过 `CODEX_HOME` 指定当前 Codex 配置目录，避免使用真实账号。

## 代理与启动

### 界面与主题

左侧导航包含账号、管理账号、添加账号、2FA 和设置。账号页的搜索框常驻，右侧刷新按钮与启动栏对齐；管理页保留编辑、移除、排序、标签、分组和批量操作。添加页提供浏览器登录、登记当前账号与批量自动登录。

2FA 直接嵌入切换器主窗口，支持验证码自动刷新、倒计时、复制和清空，不打开额外窗口。切换主题和后台刷新保留当前输入；离开 2FA 页面、隐藏主窗口或退出时清空密钥并停止计时。

侧边栏底部的「日间模式／夜间模式」按钮可即时切换主题，选择保存在当前用户设置中，重启后恢复。初次启动默认夜间模式。默认窗口为 420 × 560 DIP，接近原版大小，最小尺寸为 420 × 440 DIP。窄窗口侧栏使用图标入口并显示悬停提示，宽度达到 620 DIP 时显示完整文字。

「启动 Codex」使用整行分段按钮，默认使用已配置的代理策略；右侧下拉可选择「不使用代理启动」。该选择用于当前运行期间的独立启动操作，不修改全局代理设置。

改版专项 UI 检查与实际界面截图：

```powershell
dotnet run --project windows/CodexAccountSwitcher.UiChecks -c Release -- --appearance windows/artifacts/ui-appearance
```

默认代理为 `http://127.0.0.1:7890`。设置页支持测试、修改以及保存后自动重启切换器。主页的独立启动按钮不改变账号；已经运行的 Codex 需要先退出。

`NetworkProxy` 统一处理更新请求、后台代理环境变量、登录浏览器和客户端代理参数。Store 版客户端从安装清单查找实际可执行文件并直接启动，避免通过资源管理器激活时丢失参数与环境。代理连接失败时不会静默改为直连。仅本机登录回调和进程通信绕过代理。

账号切换前检查代理监听端口。客户端使用精确安装路径或 Store 应用标识匹配，关闭时结束匹配的进程及其子进程，最多等待 30 秒。独立 CLI 及其他目录中的同名程序不受影响。

切换期间锁定切换器、已有子窗口和托盘退出操作。启动后等待主窗口可见、未最小化、有有效客户区且连续响应至少 1 秒；开启会话恢复时，还需确认所有目标会话重新开始执行。15 秒启动提示和 25 秒恢复提示不会自动解锁，等待界面提供「结束等待」，后台完成收尾后再恢复操作；已提交账号保持生效。独立启动按钮保留原有启动行为。

## 检查与打包

```powershell
./scripts/run-tests.ps1
./scripts/package-windows.ps1
```

打包结果为 `windows/artifacts/CodexAccountHub-windows-x64.exe`。便携包包含 .NET、Swift 后台和运行时 DLL，不需要安装开发 SDK。`--self-test` 使用临时账号目录验证内置运行时与设置存储。

- [测试说明](../docs/testing.md)
- [后台协议](../docs/shared-core.md)
- [发布流程](../docs/windows-releases.md)
- [第三方许可](licenses/README.md)

## Swift 6.4 环境兼容

项目构建入口显式使用 `--build-system native`，兼容本机已验证的 Swift 6.4.4 工具链。Swift 6.4 的默认构建器在本机未能完成 C 模块构建，原生构建器可以正常编译。

若编译器启动时返回 `0xC0000142`，可使用 mimalloc 官方支持的 `MIMALLOC_DISABLE_REDIRECT=1` 环境变量关闭分配器重定向；本机已将其配置为用户环境变量。安装完成后应重新打开终端，让 PATH、SDKROOT 与该兼容设置生效。
