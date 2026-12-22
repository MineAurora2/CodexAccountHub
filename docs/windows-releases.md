# Windows 发布流程

## 版本来源

发布标签使用 `v<主版本>.<次版本>.<修订版本>`。标签必须与 `Sources/SwitcherCore/Models.swift` 中的版本以及 `windows/Directory.Build.props` 一致，由 `scripts/validate-release-tag.mjs` 校验。

若明确要求原样发布已编译文件，且其内部版本对应的正式版已存在，可使用独立的预发布标签（如 `v0.2.20-ui.1`）。发布说明必须写明 EXE 内部版本；保留旧正式版，不设为 Latest，不生成或上传自动更新清单。此路径不经过仅接受稳定版标签的签名更新流程。

## 检查和打包

本仓库当前使用本地发布流程。运行 `scripts/run-tests.ps1` 检查构建、Swift 测试、脚本测试、代理、模拟进程、界面和更新行为，再通过 `scripts/package-windows.ps1` 生成包含全部运行时的 EXE。若检查受本机运行环境限制，应在发布说明中明确记录。

便携包保持 `--self-contained true`，内置 .NET、Swift 后台和 Playwright 驱动，浏览器使用本机已安装的 Edge/Chrome。主项目仅保留 `zh-Hans` 框架语言资源；存在内嵌 `PlaywrightRuntime.zip` 时，在单文件打包前排除 NuGet 提供的第二份 `.playwright` 内容和 `playwright.ps1`。开发构建仍保留外部驱动。打包脚本要求发布暂存目录中只有一个 EXE，出现额外文件或目录会直接报错。

打包后运行 `CodexAccountHub-windows-x64.exe --self-test` 验证内置后台、设置存储和 Playwright 驱动；本机已安装 Edge 时运行 `--self-test-browser`，额外验证浏览器自动化。自检使用隔离账号目录，不访问真实登录服务。

最终发布文件为：

- `CodexAccountHub-windows-x64.exe`
- `CodexAccountHub-windows-x64.exe.sha256`
- `windows-update.json`

使用 `scripts/sign-windows-update.mjs` 和本地 `WINDOWS_UPDATE_PRIVATE_KEY` 为更新清单生成 P-256 签名，再通过 `scripts/verify-release-artifacts.mjs` 校验 EXE 大小、摘要和清单签名。提交并推送源码与对应版本标签后，使用 GitHub CLI 创建草稿、上传以上三个文件，核对后发布为最新稳定版；不覆盖已有版本。

## 自动更新源

客户端直接读取 `https://github.com/MineAurora2/CodexAccountHub/releases/latest/download/windows-update.json`。每个稳定 Release 附带签名更新清单，无需部署 GitHub Pages。签名私钥配置在本仓库 Actions Secret `WINDOWS_UPDATE_PRIVATE_KEY` 中，私钥不得提交到 Git。

客户端检查清单签名和版本，下载后核对 SHA-256 与大小，再执行替换和重启。应用 EXE 的代码签名与更新清单签名是不同机制；当前打包脚本不会为 EXE 添加代码签名。

本地构建、运行测试和打包不会自动向远程仓库发布。
