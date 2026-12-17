# Windows 测试说明

在项目根目录运行：

```powershell
./scripts/run-tests.ps1
```

需要 .NET 10 SDK、Swift 工具链和 Node.js。脚本中任一检查失败都会立即停止。

## 覆盖范围

- Swift 核心测试：旧账号分类兼容、内置标签保护、标签/分组关联、批量修改原子性与分类持久化，以及账号存储、身份解析、切换恢复、后台通信、用量、订阅、设置与重置自动化。
- 脚本测试：版本标签、Windows 发布产物、校验和、签名和更新源分页获取。
- Windows 后台集成：状态快照、中文文案、设置持久化、文件权限、异常退出和运行时缓存。
- 代理测试：地址校验、设置持久化、HTTPS 请求进入代理、Swift 订阅路由和实际后台子进程继承代理环境。
- 模拟桌面进程：启动参数、重复启动拦截、后台与隐藏窗口、无响应进程、进程树结束和同名程序隔离。
- 正常启动：代理监听不可用时仍可打开模拟客户端，不注入工具代理参数与环境、不结束已有进程、不修改全局代理配置；普通安装与 Store 安装的系统启动路径。
- 自动套餐标签：首页和管理页覆盖 free、plus、pro、其他套餐、待同步、首次查询失败和过期缓存，验证有备注、无备注、无邮箱及长邮箱的标签位置与提示。
- 精简显示：隔离注册表验证默认完整显示、切换高亮和重启记忆；检查套餐与邮箱、双周期剩余百分比和重置时间、缺失与过期数据、长邮箱、搜索与标签筛选及排序保留、账号切换确认、滚动位置，以及 420 DIP 窗口含滚动条时的文字宽度。
- 界面与更新检查：账号搜索与空结果、标签筛选、批量选择范围、编辑草稿与焦点保留、分类展示、排序查询，以及 WPF 控件绑定、代理入口、更新签名、下载校验、替换与清理。
- 2FA 检查：RFC 6238 SHA-1 向量、独立参考结果、Base32 输入、前导零、换码边界、时区和远期时间；独立窗口复用、倒计时、复制与剪贴板错误、关闭清空及退出清理。
- 批量登录：逐行解析及原始行号、首尾分隔符与密码特殊字符、重复跳过、Base32 校验、固定错误分类、认证域名限制、明文资料原子保存、驱动安全释放；Swift 覆盖成功身份核验、身份不匹配、无效/缺失凭据、取消清理、重复账号保留资料和删除登录资料。WPF 覆盖隐藏凭据、保存失败结果、运行锁、跳过与取消。
- 启动设置检查：5 小时用量默认值、已有用量选择保留；隔离注册表中的默认自启、关闭记忆和路径更新；异步代理检测、成功/失败展示、取消及禁用时跳过。测试不更改真实的开机自启项。
- 中文界面检查：使用英文区域环境验证界面与日期仍为中文、设置页没有语言控件；兼容旧版四种语言设置，保留其他偏好，保存时删除语言字段；后台拒绝已移除的语言命令，并保留用量周期命令的兼容性。

测试使用虚构凭据、模拟程序和临时目录，不会切换真实账号或结束用户的 Codex 会话。默认代理回归使用本地临时监听器，不依赖 7890 端口或互联网。

## 真实代理连接测试

仅运行临时模拟客户端的桌面检查（跳过对本机已安装 Codex 的包身份读取）：

```powershell
dotnet build windows/CodexAccountSwitcher.CloseFixture -c Release
dotnet run --project windows/CodexAccountSwitcher.Checks -c Release -- desktop-close windows/CodexAccountSwitcher.CloseFixture/bin/Release/net10.0-windows/ChatGPT.exe --isolated
```

省略 `--isolated` 时还会读取本机正在运行的 Codex，并验证其 Store 包身份匹配；不会关闭真实客户端。

```powershell
dotnet run --project windows/CodexAccountSwitcher.Checks -c Release -- proxy --live
```

该命令会额外通过 `http://127.0.0.1:7890` 访问 ChatGPT，需要本机代理正在运行。可在 `proxy` 后传入 `SwitcherHost.exe` 路径，额外检查真实 Swift 后台的订阅路由。

## 界面截图

批量导入、分类、存储与驱动检查已纳入默认脚本。真实 Edge 本地模拟页面检查可单独运行，不访问真实登录服务、不使用真实账号：

```powershell
dotnet run --project windows/CodexAccountSwitcher.Checks -c Release -- batch-login --browser
```

此检查覆盖邮箱、密码、2FA、授权、邮件验证暂停与恢复、取消、停用/密码/限流提示及下一周期最多一次的 2FA 重试。需要已安装 Edge。打包后运行 `CodexAccountHub-windows-x64.exe --self-test-browser` 可额外验证内嵌驱动和 Edge 控制；普通 `--self-test` 只验证驱动启动，无需浏览器。

登录结果回归还覆盖初始导航失败后的页面恢复，以及浏览器关闭/自动化中断与后台保存之间的竞态；只有后台确认成功才算成功，等待到期、取消及真实代理启动故障仍会失败。

后台完成通知失败但本次登录已新建凭据时，会关闭原会话并使用该账号的独立后台重新读取身份；只有返回身份与新凭据一致才允许恢复成功。回归覆盖恢复成功、缺失凭据、身份不一致和登录前已有旧凭据，防止把失败尝试或旧登录当作成功。

批量登录窗口检查覆盖默认额外重试 3 次、修改次数、0 次禁用、重试后成功、耗尽次数后的失败结果、密码/2FA/身份不匹配不重试，以及重试等待期间的跳过和取消。运行时重试设置锁定，任务结束恢复可编辑。

页面节奏检查使用浏览器计时，验证邮箱、密码、2FA 和授权页面均至少停留 0.5 秒后提交，并输出四个页面的实际停留时间；取消等待必须在填写密码前生效。

自动提交 2FA 的页面使用填写后立即移除输入框的夹具，验证不会继续对已消失的控件发送回车，也不会因页面操作超时提前结束后台登录。

真实登录验收工具为 `batch-live <SwitcherHost.exe路径>`，仅从标准输入读取账号文本，使用 `%LOCALAPPDATA%\Codex Account Switcher Acceptance\<时间>\` 保存隔离资料，成功后包含明文 `login.json`。此入口不会被默认测试调用，不将凭据放入命令行参数或测试夹具；真实验收应使用当前任务授权的测试账号。

2FA 算法检查可独立运行，无需 Swift 后台：

```powershell
dotnet run --project windows/CodexAccountSwitcher.Checks -c Release -- totp
```

```powershell
dotnet run --project windows/CodexAccountSwitcher.UiChecks -c Release
```

截图默认写入 `windows/artifacts/ui/`，使用虚构账号。便携包的 `--self-test` 模式用于验证打包后内置运行时和隔离设置存储。

设置页使用「通用 / 网络代理 / 自动化 / 更新」四个顶部标签。界面检查覆盖分类切换后的固定高度、代理草稿保留、后台刷新后的标签与草稿保留，以及各分类中的原有设置行为。对应截图为 `settings-zh.png`、`settings-proxy-zh.png`、`settings-automation-zh.png` 和 `settings-updates-zh.png`。

2FA 截图为 `two-factor-zh.png`、`two-factor-copy-zh.png`，主页入口截图为 `accounts-2fa-zh.png`，中文设置页截图为 `settings-zh.png`。测试不会修改系统剪贴板；复制行为通过注入的剪贴板操作验证。
