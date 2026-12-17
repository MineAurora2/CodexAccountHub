# Windows 界面与后台协议

## 职责

- `SwitcherCore`：账号模型、设置、中文文案、凭据与登记表、Codex 通信、订阅、重置自动化及切换流程。
- `SwitcherHost`：将核心能力封装为标准输入输出上的逐行 JSON 消息。
- `CoreClient`：启动后台、发送命令、接收快照并将系统操作交给 Windows 适配器。
- `MainWindow`：WPF 界面、账号操作入口与代理设置。
- `NetworkProxy`：代理校验、HTTP 客户端、进程环境和 Chromium 启动参数。
- `SwitcherPlatform`：Windows 文件权限、原子替换与底层进程操作。

## 消息

每条请求包含递增标识和命令。后台发送状态快照、完成或错误消息、低额度提醒，以及打开浏览器、关闭或重启客户端等系统请求。界面执行系统请求后返回对应结果。

后台将一次逻辑操作中的状态变化合并为快照；中文文案字典仅在初始化时传输，后续快照复用。软件仅支持简体中文，不再提供 `language` 命令，设置快照和保存的设置中不再包含语言选项。旧设置中的语言字段在读取时忽略。账号凭据与令牌不通过界面协议传输。

`statusBarUsageWindow` 命令仍使用请求中的 `language` 字段传递 `fiveHour` 或 `weekly`，此字段用于用量周期，不代表界面语言。

`refresh` 命令刷新所有已保存账号的额度与订阅；已有额度刷新任务时复用该任务，等待额度、订阅及相关清理完成后回复 `completed`，供界面保持「刷新中…」状态。单个账号查询失败通过快照中的额度或订阅错误返回，并保留已有缓存。

## 自动切换协议

`autoSwitch` 命令通过同名对象一次提交 `enabled`、`window`（`fiveHour` / `weekly`）、`threshold`（0～99）和 `strategy`（`quotaPriority` / `resetPriority` / `sequential`）。后台验证后原子保存；快照的 `settings.autoSwitch` 返回有效配置，`automaticSwitchStatus` 返回主页状态。缺少新字段的旧设置采用默认关闭、5 小时、5%、额度优先。

后台以 `canAutoSwitch` 平台请求查询客户端是否运行、是否处于更新或退出等阻塞状态；Windows 通过 `platformReply.value` 返回布尔值。旧平台操作不需要返回值。通用 `notification` 消息带 `title` / `message`，由 Windows 托盘显示。`switchFinished` 在手动或自动切换事务结束时发送，Windows 据此清理尚未消费的会话恢复计划，覆盖失败路径。批量锁会同时暂停核心自动切换。

## 批量自动登录协议

Windows 通过 `beginBatch` / `endBatch` 持有批量任务锁。任务期间后台拒绝其他添加、登记、切换、移除及分类修改，允许状态与用量查询。

`addAutomated` 请求包含 `expectedEmail`，请求本身的 `id` 也是该次登录的操作标识。该命令等待 OAuth、凭据写入、身份核验和账号登记完成后才回复；成功的 `completed` 包含 `accountID`。对应的 `openBrowser` 系统请求额外包含 `operationID`，Windows 只为匹配的任务打开独立自动化浏览器，密码和 2FA 密钥不经 stdio 传输。

取消发送 `cancelAutomated` 和对应的 `operationID`，仅取消匹配的后台任务。Windows 等待原始 `addAutomated` 回复并完成浏览器清理后才能开始下一条或释放批量锁。错误回复只包含固定脱敏信息及 `errorCode`：`cancelled`、`identityMismatch`、`duplicate` 或 `oauthFailed`；浏览器层另行提供密码、2FA、停用、限流、网络、人工处理等分类。

`login.json` 由 Windows 层在成功登记后使用原子写入保存，字段为 `email`、`password`、`secret`，内容按用户配置为明文，保留当前用户专属 ACL。它不属于账号快照或登记表；Swift 删除账号目录时一并移除。

## 后台运行时

正式包内嵌 Swift 后台与运行时压缩包，启动时按压缩包摘要解压和校验文件。后台路径可通过 `CODEX_SWITCHER_HOST_PATH` 指定。退出时关闭输入、等待后台结束，超时后结束进程树。

代理设置在切换器启动时读取。修改代理后重启切换器，使新启动的后台继承完整环境，避免只更新界面而后台继续使用旧设置。

## 账号分类协议

快照新增 `tags` 和 `groups` 数组，每项为 `{ id, name, builtIn }`；账号 `profile` 新增可空的 `tagIDs`、`groupID`，并向 Windows DTO 暴露已有的 `lastUsedAt`。旧账号缺失分类字段时视为无标签、未分组。标签与分组使用稳定 UUID，内置标签使用固定 UUID。

新增 `organize` 命令，请求通过 `organization` 传递修改内容：

```json
{"id":2,"command":"organize","organization":{"action":"create","kind":"group","name":"工作"}}
```

- `create`、`rename`、`delete`：`kind` 为 `tag` 或 `group`；改名/删除传 `categoryID`，创建/改名传 `name`。内置标签不可改名或删除。
- `details`：传 `accountIDs`、完整 `tagIDs`、`groupID`、`note`，保存账号资料；空分组或省略 `groupID` 表示未分组，空备注表示移除备注。
- `addTags`、`removeTags`：传 `accountIDs`、`tagIDs`，追加或移除标签，保留其他标签。
- `setGroup`：传 `accountIDs`、`groupID`；空分组或省略 `groupID` 表示移回未分组。

后台在一次写入之前校验全部引用和名称，失败时整批不生效。成功后通过现有快照/完成消息更新界面。搜索、筛选和排序在展示层处理，不改变后台切换和刷新行为。
