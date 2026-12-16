# Windows 测试说明

在项目根目录运行：

```powershell
./scripts/run-tests.ps1
```

需要 .NET 10 SDK、Swift 工具链和 Node.js。脚本中任一检查失败都会立即停止。

## 覆盖范围

- Swift 核心测试：旧账号分类兼容、内置标签保护、标签/分组关联、批量修改原子性与分类持久化，以及账号存储、身份解析、切换恢复、后台通信、用量、订阅、设置与重置自动化。
- 脚本测试：版本标签、Windows 发布产物、校验和、签名和更新源分页获取。
- Windows 后台集成：状态快照、本地化、设置持久化、文件权限、异常退出和运行时缓存。
- 代理测试：地址校验、设置持久化、HTTPS 请求进入代理、Swift 订阅路由和实际后台子进程继承代理环境。
- 模拟桌面进程：启动参数、重复启动拦截、后台与隐藏窗口、无响应进程、进程树结束和同名程序隔离。
- 界面与更新检查：账号搜索与空结果、标签筛选、批量选择范围、编辑草稿与焦点保留、分类展示、排序查询，以及 WPF 控件绑定、代理入口、更新签名、下载校验、替换与清理。
- 2FA 检查：RFC 6238 SHA-1 向量、独立参考结果、Base32 输入、前导零、换码边界、时区和远期时间；独立窗口复用、倒计时、复制与剪贴板错误、关闭清空及退出清理。
- 启动设置检查：简体中文与 5 小时用量默认值、已有选择保留；隔离注册表中的默认自启、关闭记忆和路径更新；异步代理检测、成功/失败展示、取消及禁用时跳过。测试不更改真实的开机自启项。

测试使用虚构凭据、模拟程序和临时目录，不会切换真实账号或结束用户的 Codex 会话。默认代理回归使用本地临时监听器，不依赖 7890 端口或互联网。

## 真实代理连接测试

```powershell
dotnet run --project windows/CodexAccountSwitcher.Checks -c Release -- proxy --live
```

该命令会额外通过 `http://127.0.0.1:7890` 访问 ChatGPT，需要本机代理正在运行。可在 `proxy` 后传入 `SwitcherHost.exe` 路径，额外检查真实 Swift 后台的订阅路由。

## 界面截图

2FA 算法检查可独立运行，无需 Swift 后台：

```powershell
dotnet run --project windows/CodexAccountSwitcher.Checks -c Release -- totp
```

```powershell
dotnet run --project windows/CodexAccountSwitcher.UiChecks -c Release
```

截图默认写入 `windows/artifacts/ui/`，使用虚构账号。便携包的 `--self-test` 模式用于验证打包后内置运行时和隔离设置存储。

2FA 截图为 `two-factor-zh.png`、`two-factor-en.png`，主页入口截图为 `accounts-2fa-zh.png`。测试不会修改系统剪贴板；复制行为通过注入的剪贴板操作验证。
