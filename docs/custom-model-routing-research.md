# 自定义模型与中转站路由可行性调研

调研日期：2026-12-17。对象：本仓库 Windows 账号切换器，以及由其启动的 Codex 客户端。

## 结论与证据范围

可以加入。首选方案是在切换器内管理独立的模型路由配置，使用 Codex 原生自定义 Provider 接入支持 Responses API 的中转站。请求仍由 Codex 发出，切换器负责配置、密钥、应用和恢复。

本次完成源码审查、官方文档核对和本地 CLI 模拟接口验证；没有实现产品功能，没有修改用户的 Codex 配置或登录凭据，没有连接真实中转站。

| 判断 | 证据与限制 |
| --- | --- |
| 自定义地址、Key、模型名可驱动请求 | 本机 Codex CLI 0.171.0 已在临时 CODEX_HOME 中验证 |
| Windows 桌面客户端存在官方配置路径 | 官方网关接入文档明确列出 Windows 用户配置位置；目标桌面版仍需单独验收 |
| 任意模型别名需要能力元数据设计 | 本地测试可请求未知名称，但出现 fallback metadata 警告；成功出字不能证明完整兼容 |
| 真实站点可用性 | 尚未验证，取决于站点协议、模型能力和客户端版本 |

## 现有项目的接入位置

当前结构是 WPF 界面 → Swift Host → SwitcherCore；模型推理由外部 Codex 客户端完成。

- `Sources/SwitcherCore/SwitchService.swift`：关闭桌面客户端、保存当前凭据、安装目标凭据、核验身份、提交账号、重新打开客户端。适合复用进程交接思路，但不能直接把 API 路由当成 ChatGPT 账号。
- `Sources/SwitcherCore/AccountStore.swift`：账号切换主要操作 `auth.json`，目前没有管理 `config.toml`。
- `Sources/SwitcherCore/ParsedCredential.swift`：本地身份识别依赖 tokens 和 ChatGPT account ID。
- `Sources/SwitcherCore/CodexClient.swift`：账号解析需要 account ID 或邮箱；纯中转 API Key 无法自然满足此身份模型。后台另有独立 app-server 会话及环境变量过滤，新增路由后需要维持管理请求与推理配置的边界。
- `windows/CodexAccountSwitcher.Core/DesktopController.cs`：已有关闭、启动、直接可执行文件启动和代理注入。正常启动可能使用 Shell / Explorer，源码明确指出 Explorer 激活会丢失参数和环境变量。
- `windows/CodexAccountSwitcher.Core/NetworkProxy.cs`：管理 HTTP 传输代理，地址校验不允许路径；这与带 `/v1` 路径的模型服务地址是两种设置。
- `Sources/SwitcherHost/Host.swift`、`windows/CodexAccountSwitcher.Core/CoreClient.cs`：需要扩展路由管理命令与脱敏状态。现有协议明确不传账号凭据，新增 Key 输入也要设计对应的本机安全传递方式。
- `windows/CodexAccountSwitcher/MainWindow.cs`：可增加独立“模型路由”入口与当前生效状态。

## 路径比较

| 路径 | 能解决的问题 | 代价与适用范围 | 建议 |
| --- | --- | --- | --- |
| 自定义 Provider + 配置切换 | 中转地址、Key、自定义模型、多个路由方案保存与切换 | 需要配置合并、密钥保存、启动注入和恢复机制 | 首版采用 |
| 内置 OpenAI Provider 的地址覆盖 | 单一 OpenAI 兼容端点的地址替换 | 配置更少，但认证模式、覆盖范围和版本差异仍需核对 | 可作兼容选项 |
| 本地模型网关 | 同一入口按模型分发到不同站点、模型改名、故障切换、协议转换 | 增加服务生命周期、流式转发、工具协议和诊断负担 | 有明确自动路由需求后再做 |

原生 Provider 的一个 `base_url` 对应一个接口入口。若用户需要“模型 A 固定去站点 A、模型 B 固定去站点 B”，可以先保存两份路由方案并手动应用；若需要同一入口在每次请求时按模型自动分发，则应由中转站路由规则或本地网关完成。

不建议通过 HTTPS 解密或修改客户端内部文件接入。现有原生配置已提供所需入口。

## 推荐的首版范围

新增独立 `ModelRoute`，建议包含：

- 稳定 ID、显示名称、Provider ID。
- Base URL、默认模型名、可选模型列表。
- 密钥引用、认证方式，首版优先 Bearer API Key。
- 可选模型目录引用、上次测试结果、当前应用状态。

账号身份与模型路由分别保存。主页同时显示当前 ChatGPT 账号和当前推理路由，避免把账号套餐额度展示成中转站余额。中转站余额查询属于站点专用适配，可另行增加。

推荐操作：新增 / 编辑 / 删除路由、测试 Responses 连接、应用并重启 Codex、恢复应用前的配置。首版可先支持一个中转站与一个默认模型，再扩展多个方案。

典型配置如下，仅为说明，没有写入用户配置：

```toml
# 与用户已有配置合并；顶层键必须位于表头之前。
model = "MODEL_ID_ACCEPTED_BY_RELAY"
model_provider = "account_hub_relay"

[model_providers.account_hub_relay]
name = "我的中转站"
base_url = "https://relay.example.com/v1"
env_key = "ACCOUNT_HUB_RELAY_API_KEY"
wire_api = "responses"
requires_openai_auth = false
supports_websockets = false
```

`base_url` 应填写站点提供的 API 根地址。上述示例请求会到 `/v1/responses`，不能再把完整 `/responses` 填入根地址。不同站点可能使用其他路径前缀，需要按其接口说明设置。

这里显式关闭 WebSocket，作为先验证 HTTP SSE 的起点；若站点和客户端均支持，再单独验收 WebSocket。示例不代表模型列表、工具或联网能力已经可用。

## 必须解决的工程细节

### 配置保存与恢复

使用实际 `CODEX_HOME` 下的用户级配置。不能把项目目录内 `.codex/config.toml` 当作可靠的 Provider 覆盖入口；当前官方文档说明项目级 Provider 配置会被忽略。

需要能保留用户其他配置的 TOML 编辑方案。仓库目前没有 TOML 依赖，选择依赖或实现有限编辑器时应专门评估注释、重复键和表作用域，不能用全文件覆盖代替合并。

应用流程建议：获取操作锁 → 校验并备份受管字段 → 关闭客户端并确认退出 → 原子保存 → 通过确定的启动路径启动 → 提交路由状态。失败时恢复本次修改；进程崩溃后应能根据事务记录恢复。再次写入或恢复前比较文件版本，防止覆盖用户或 Codex 同时作出的修改。

恢复时应恢复应用前的值及“原来未设置”的状态，而不是只强行设置 `model_provider = "openai"`。切换原有账号时，应明确继续使用当前中转还是恢复官方路由，避免身份切换成功但请求仍走此前端点。

### Key 保存和启动方式

建议 Windows Credential Manager 或当前用户 DPAPI 保存，配置中只写环境变量名。不要把 Key 放进账号清单、快照、日志、命令行或普通 TOML。

由切换器直接启动客户端时，把所选 Key 注入该子进程。该启动方式不应依赖是否启用 HTTP 代理；现有“代理关闭就走正常 Shell 启动”的分支需要调整。

这种进程环境注入只覆盖经切换器启动的实例。用户直接点击系统快捷方式启动时，必须另行解决密钥可用性；可以在首版明确其启动约束，后续评估客户端版本支持的凭据助手。不要为方便而默认写入全局明文环境变量。

目标桌面版还需检查启动器与实际 app-server 的环境继承。新路由应用时必须处理已有进程复用，不能只启动第二个实例后就宣告生效。

### 账号管理与路由的隔离

首版建议保留 ChatGPT `auth.json`，让中转站通过自定义 Provider 的独立凭据认证。不要将中转 Key 写成伪造的 ChatGPT tokens。

账号后台的登录、身份检查、用量和订阅仍按各自的官方认证链路运行。需要验证活动目录中的 Provider 设置是否影响后台 app-server 启动或身份结果；必要时为管理会话显式指定配置，或使用受控的独立配置目录。

如果未来支持完全没有 ChatGPT 登录的纯 API 使用，应再扩展“无 ChatGPT 活动账号”的状态。现有账号同步、切换和订阅逻辑不能直接假定 API Key 具有邮箱、套餐或 ChatGPT 额度。

### 模型兼容性

模型 ID 应允许手动填写。站点 `/models` 列表只能作为输入辅助：返回模型 ID 不等于包含 Codex 所需的模型能力元数据。

对客户端已识别、且能力匹配的真实模型名，可以复用其目录信息；对自定义别名，应按客户端版本评估 Codex 模型目录文件或兼容目录端点。需要匹配上下文长度、推理参数、工具格式等能力，不能只改一个展示名称。

## 本地验证记录

运行本机 `codex-cli 0.171.0`，使用临时目录作为 `CODEX_HOME`，启动仅监听 `127.0.0.1` 随机端口的模拟 HTTP 服务。Key 为固定测试字符串，不使用真实账号凭据；临时目录在完成后清理。

配置选择 `research_relay`，模型名为 `route-test-model`，接口根地址为本地 `/v1`，禁用 WebSocket。模拟服务返回 Responses SSE 事件及 `response.completed`。

观察结果：

```text
CLI exit code: 0
Request method: POST
Request path: /v1/responses
Request model: route-test-model
Request stream: true
Expected dummy Bearer key received: true
Number of tool definitions in request: 8
Assistant reply: ROUTE_OK
```

未知模型名触发缺少 metadata 的警告，随后使用 fallback metadata 完成回复。因此已验证自定义配置、认证头、模型名传递、HTTP Responses 与模拟流式完成。请求携带工具定义不代表工具调用已经验证。

尚未验证：目标 Windows 桌面版本、真实站点、真实上游路由、模型能力目录、工具调用及结果回传、多轮对话、长上下文压缩、错误恢复和登录态组合。

## 后续验证顺序

1. 确认目标桌面版及其内置 CLI 版本，使用隔离配置验证启动注入、Provider 生效和新会话行为。
2. 选定一个真实中转站，确认 Base URL、模型 ID、认证方式及 Responses 支持；以最小请求验证流式完成。
3. 验证无副作用工具调用及结果回传，再验证多轮对话。若启用 WebSocket 或特殊能力，分别验证。
4. 实现单路由的配置合并、备份、原子应用、恢复和状态展示；验证重启失败、文件并发修改、账号切换和自定义 CODEX_HOME。
5. 扩展多方案管理。仅在需要按请求自动分发或协议转换时引入本地网关。

测试入口不能只做 GET /models 或连接检查。真实接入需要观察请求到达的服务端、模型字段及网关侧实际目标；模型在回复中自称哪个模型不能作为路由证据。

## 官方资料

- [自定义 Provider 与高级配置](https://learn.chatgpt.com/docs/config-file/config-advanced)：原生配置路径与 Provider 示例。
- [配置参考](https://learn.chatgpt.com/docs/config-file/config-reference)：Provider 字段、Responses 协议与项目配置边界。
- [连接模型网关](https://learn.chatgpt.com/docs/enterprise/connect-to-a-gateway)：Windows 配置入口、API Key 环境、模型目录。
- [网关兼容性要求](https://learn.chatgpt.com/docs/enterprise/gateway-compatibility)：SSE、工具回传、会话续接、模型路由等验收依据。

文档代表调研时的官方说明；产品实现仍应以实际支持的 Codex 版本为兼容基线。
