# Windows 界面与后台协议

## 职责

- `SwitcherCore`：账号模型、设置、本地化、凭据与登记表、Codex 通信、订阅、重置自动化及切换流程。
- `SwitcherHost`：将核心能力封装为标准输入输出上的逐行 JSON 消息。
- `CoreClient`：启动后台、发送命令、接收快照并将系统操作交给 Windows 适配器。
- `MainWindow`：WPF 界面、账号操作入口与代理设置。
- `NetworkProxy`：代理校验、HTTP 客户端、进程环境和 Chromium 启动参数。
- `SwitcherPlatform`：Windows 文件权限、原子替换与底层进程操作。

## 消息

每条请求包含递增标识和命令。后台发送状态快照、完成或错误消息、低额度提醒，以及打开浏览器、关闭或重启客户端等系统请求。界面执行系统请求后返回对应结果。

后台将一次逻辑操作中的状态变化合并为快照；本地化字典在初始化和切换语言时传输。账号凭据与令牌不通过界面协议传输。

## 后台生命周期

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
