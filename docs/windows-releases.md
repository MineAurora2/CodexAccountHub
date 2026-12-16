# Windows 发布流程

## 版本来源

发布标签使用 `v<主版本>.<次版本>.<修订版本>`。标签必须与 `Sources/SwitcherCore/Models.swift` 中的版本以及 `windows/Directory.Build.props` 一致，由 `scripts/validate-release-tag.mjs` 校验。

## 检查和打包

`windows.yml` 在 Windows 运行构建、Swift 测试、脚本测试、代理检查、模拟进程、界面和更新检查，并生成包含全部运行时的 EXE。`scripts/package-windows.ps1` 是本地打包入口。

最终发布文件为：

- `Codex-Account-Switcher-windows-x64.exe`
- `Codex-Account-Switcher-windows-x64.exe.sha256`
- `windows-update.json`

`release.yml` 等待版本校验与 Windows 构建通过，使用 `WINDOWS_UPDATE_PRIVATE_KEY` 对更新清单进行 P-256 签名，校验 EXE 大小、摘要、清单签名及版本后，创建草稿并发布。不会覆盖已存在的发布。

## 自动更新源

`pages.yml` 仅部署 Windows 更新清单。更新源脚本从已发布的稳定版本选取带签名的 Windows 清单，验证签名后写入 `site/updates/windows/latest.json`，保留客户端现有更新地址。

客户端检查清单签名和版本，下载后核对 SHA-256 与大小，再执行替换和重启。应用 EXE 的代码签名与更新清单签名是不同机制；当前打包脚本不会为 EXE 添加代码签名。

本地构建、运行测试和打包不会自动向远程仓库发布。
