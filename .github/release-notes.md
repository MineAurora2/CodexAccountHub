# CodexAccountHub Windows 版本更新

- 程序窗口、托盘、产品信息及发布文件统一使用 CodexAccountHub。
- 自动更新来自 MineAurora2/CodexAccountHub 的最新稳定 Release，使用本仓库独立的 P-256 签名密钥验签。
- 支持 Windows 原生界面、多账号管理、标签分组、用量查询、账号切换与 HTTP 代理。
- Windows x64 便携 EXE 包含 .NET 与 Swift 运行时，无需安装开发 SDK。
- 为兼容已有账号和设置，保留旧版数据目录及设置存储。

下载 EXE 后可使用同名 SHA-256 校验文件检查完整性。切换账号前请先完成或停止客户端中的任务。
从 v0.2.5 升级到此版本需要手动下载一次；此后的更新将使用本仓库的签名更新源。
