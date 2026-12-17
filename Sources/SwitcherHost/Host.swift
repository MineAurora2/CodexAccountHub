import Foundation
import SwitcherCore

private struct AutoSwitchRequest: Decodable, Sendable {
    let enabled: Bool
    let window: String
    let threshold: Int
    let strategy: String
}

private struct Request: Decodable, Sendable {
    let id: Int
    let command: String
    var accountID: UUID?
    var targetAccountID: UUID?
    var organization: OrganizationChange?
    var note: String?
    var lowUsageThreshold: Int?
    var value: Bool?
    var language: String? // Legacy wire field for statusBarUsageWindow; no UI language switching.
    var error: String?
    var operationID: Int?
    var expectedEmail: String?
    var autoSwitch: AutoSwitchRequest?
}

private struct SnapshotEnvelope: Encodable {
    let kind = "snapshot"
    let state: AccountSnapshot
}

private struct CompletedEnvelope: Encodable {
    let kind = "completed"
    let id: Int
    let error: String?
    var accountID: UUID? = nil
    var errorCode: String? = nil
}

private struct PlatformEnvelope: Encodable {
    let kind = "platform"
    let id: Int
    let method: String
    let url: String?
    var operationID: Int? = nil
}

private struct ProtocolErrorEnvelope: Encodable {
    let kind = "protocolError"
    let error: String
}

private struct LowUsageEnvelope: Encodable {
    let kind = "lowUsage"
    let title: String
    let message: String
}

private struct NotificationEnvelope: Encodable {
    let kind = "notification"
    let title: String
    let message: String
}
private struct SwitchFinishedEnvelope: Encodable { let kind = "switchFinished" }
private struct SwitchStartedEnvelope: Encodable { let kind = "switchStarted" }

private struct DesktopAdapter: DesktopControlling {
    let host: Host
    func closeDesktop() async throws { _ = try await host.platform("closeDesktop") }
    func reopenDesktop() async throws { _ = try await host.platform("reopenDesktop") }
}

@MainActor
final class Host {
    private let environment: [String: String]
    private let writeOutput: @Sendable (Data) throws -> Void
    private(set) var controller: AccountController?
    private var nextID = 0
    private var batchActive = false
    private var automatedOperationID: Int?
    private var pending: [Int: CheckedContinuation<Bool, any Error>] = [:]
    private var commands: [Int: Task<Void, Never>] = [:]
    private var snapshotTask: Task<Void, Never>?
    private let encoder: JSONEncoder = {
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = ISO8601Timestamp.encodeDateStrategy
        return encoder
    }()
    private let decoder = JSONDecoder()

    init(
        environment: [String: String] = ProcessInfo.processInfo.environment,
        writeOutput: @escaping @Sendable (Data) throws -> Void = { try FileHandle.standardOutput.write(contentsOf: $0) }
    ) {
        self.environment = environment
        self.writeOutput = writeOutput
    }

    func waitForIdle() async {
        while let task = commands.values.first ?? snapshotTask {
            await task.value
        }
    }

    func platform(_ method: String, url: URL? = nil) async throws -> Bool {
        nextID += 1
        let id = nextID
        return try await withCheckedThrowingContinuation { continuation in
            pending[id] = continuation
            send(PlatformEnvelope(id: id, method: method, url: url?.absoluteString, operationID: automatedOperationID))
        }
    }

    func accept(_ line: String) {
        do {
            let request = try decoder.decode(Request.self, from: Data(line.utf8))
            if request.command == "platformReply" {
                guard let continuation = pending.removeValue(forKey: request.id) else { return }
                if let error = request.error { continuation.resume(throwing: HostError.message(error)) }
                else { continuation.resume(returning: request.value ?? false) }
                return
            }
            guard commands[request.id] == nil else { return }
            commands[request.id] = Task {
                do {
                    if request.command == "addAutomated" {
                        guard batchActive, automatedOperationID == nil, let email = request.expectedEmail,
                              let model = controller else { throw HostError.message("自动登录任务状态无效。") }
                        automatedOperationID = request.id
                        defer { automatedOperationID = nil }
                        let accountID = try await model.addAutomatedAccount(expectedEmail: email)
                        flushPendingSnapshot()
                        send(CompletedEnvelope(id: request.id, error: nil, accountID: accountID))
                    } else {
                        try await execute(request)
                        flushPendingSnapshot()
                        send(CompletedEnvelope(id: request.id, error: nil))
                    }
                } catch {
                    flushPendingSnapshot()
                    if request.command == "addAutomated" {
                        let code: String
                        if error is CancellationError { code = "cancelled" }
                        else if let loginError = error as? AutomatedLoginError {
                            switch loginError {
                            case .identityMismatch: code = "identityMismatch"
                            case .invalidCredential: code = "invalidCredential"
                            }
                        }
                        else if let storeError = error as? AccountStoreError, case .duplicateAccount = storeError { code = "duplicate" }
                        else if let clientError = error as? CodexClientError {
                            switch clientError {
                            case .identityUnavailable: code = "identityUnavailable"
                            case .malformedResponse: code = "invalidResponse"
                            case .timeout: code = "timeout"
                            case .connectionClosed, .connectionClosedWithDetails: code = "backendClosed"
                            case .remoteError: code = "backendRejected"
                            case .loginFailed: code = "loginRejected"
                            default: code = "oauthFailed"
                            }
                        }
                        else { code = "oauthFailed" }
                        send(CompletedEnvelope(id: request.id, error: "自动登录未完成。", errorCode: code))
                    } else {
                        send(CompletedEnvelope(id: request.id, error: error.localizedDescription))
                    }
                }
                commands[request.id] = nil
            }
        } catch {
            send(ProtocolErrorEnvelope(error: "后台命令无效。"))
        }
    }

    private func execute(_ request: Request) async throws {
        if request.command == "initialize" {
            guard controller == nil else { throw HostError.message("后台已经初始化。") }
            let store = AccountStore(
                baseURL: environment["CODEX_SWITCHER_DATA_HOME"].map { URL(fileURLWithPath: $0) },
                activeHomeURL: environment["CODEX_HOME"].map { URL(fileURLWithPath: $0) }
            )
            let codex = CodexClient(openBrowser: { [self] url in
                guard CodexClient.isSafeSignInURL(url) else {
                    throw HostError.message("不支持此登录地址。")
                }
                _ = try await platform("openBrowser", url: url)
            })
            let model = AccountController(
                store: store,
                codex: codex,
                switchService: SwitchService(desktop: DesktopAdapter(host: self), store: store, codex: CredentialIdentity()),
                subscriptionClient: LiveSubscriptionClient(),
                automaticSwitchAllowed: { [weak self] in
                    guard let self, !self.batchActive else { return false }
                    return (try? await self.platform("canAutoSwitch")) ?? false
                }
            )
            controller = model
            await model.start()
            guard !Task.isCancelled else { return }
            model.onChange = { [weak self] in self?.scheduleSnapshot() }
            model.onLowUsage = { [weak self] title, message in
                self?.send(LowUsageEnvelope(title: title, message: message))
            }
            model.onAutomationNotification = { [weak self] title, message in
                self?.send(NotificationEnvelope(title: title, message: message))
            }
            model.onSwitchFinished = { [weak self] in self?.send(SwitchFinishedEnvelope()) }
            model.onSwitchStarted = { [weak self] in self?.send(SwitchStartedEnvelope()) }
            sendSnapshot(forceStrings: true)
            await model.startBackgroundUsageRefresh()
            return
        }
        guard let model = controller else { throw HostError.message("请先初始化后台。") }
        guard !model.isSwitchingAccount else {
            throw HostError.message("账号正在切换，请等待客户端启动和会话恢复完成。")
        }
        if batchActive && ["add", "cancelAdd", "register", "switch", "remove", "organize", "move", "setAccountNote"].contains(request.command) {
            throw HostError.message("请先完成或取消批量登录。")
        }
        switch request.command {
        case "beginBatch":
            await model.cancelAutomaticQuotaCheck()
            guard !batchActive, !model.isAddingAccount, !model.isMutating else { throw HostError.message("已有账号操作正在进行。") }
            batchActive = true
            model.automaticSwitchSuspended = true
        case "endBatch":
            guard automatedOperationID == nil else { throw HostError.message("请等待登录清理完成。") }
            batchActive = false
            model.automaticSwitchSuspended = false
        case "cancelAutomated":
            if let operationID = request.operationID, operationID == automatedOperationID { commands[operationID]?.cancel() }
        case "refresh":
            await model.cancelAutomaticQuotaCheck()
            model.refreshWeeklyUsage()
            await model.waitForWeeklyUsageRefresh()
        case "add": model.addAccount()
        case "cancelAdd": model.cancelAddingAccount()
        case "register": await model.registerCurrentAccount()
        case "switch":
            guard let id = request.accountID else { throw HostError.message("缺少账号标识。") }
            await model.switchAccount(to: id)
        case "remove":
            guard let id = request.accountID else { throw HostError.message("缺少账号标识。") }
            await model.removeAccount(id: id)
        case "organize":
            guard let change = request.organization else { throw HostError.message("缺少分类修改内容。") }
            try await model.organize(change)
        case "setAccountNote":
            guard let id = request.accountID, let note = request.note else {
                throw HostError.message("缺少账号标识或备注。")
            }
            try await model.setAccountNote(id: id, note: note)
        case "move":
            guard let id = request.accountID, let targetID = request.targetAccountID else {
                throw HostError.message("缺少账号标识。")
            }
            await model.moveAccount(id: id, to: targetID)
        case "percentage":
            guard let value = request.value else { throw HostError.message("缺少设置值。") }
            await model.setShowsMenuBarPercentage(value)
        case "fiveHour":
            guard let value = request.value else { throw HostError.message("缺少设置值。") }
            await model.setShowsFiveHourUsage(value)
        case "autoReset":
            guard let value = request.value else { throw HostError.message("缺少设置值。") }
            await model.setAutoResetEnabled(value)
        case "autoSwitch":
            guard let value = request.autoSwitch,
                  let window = StatusBarUsageWindow(rawValue: value.window),
                  let strategy = AutoSwitchStrategy(rawValue: value.strategy) else {
                throw HostError.message("自动切换设置无效。")
            }
            try await model.setAutoSwitchSettings(AutoSwitchSettings(enabled: value.enabled, window: window,
                                                                   threshold: value.threshold, strategy: strategy))
        case "statusBarUsageWindow":
            guard let raw = request.language, let window = StatusBarUsageWindow(rawValue: raw) else {
                throw HostError.message("状态栏用量周期无效。")
            }
            await model.setStatusBarUsageWindow(window)
        case "lowUsageThreshold":
            try await model.setLowUsageThreshold(request.lowUsageThreshold)
        case "dismissError": model.dismissError()
        default: throw HostError.message("未知的后台命令。")
        }
    }

    private func scheduleSnapshot() {
        guard snapshotTask == nil else { return }
        snapshotTask = Task { @MainActor [weak self] in
            guard let self, !Task.isCancelled else { return }
            self.snapshotTask = nil
            self.sendSnapshot()
        }
    }

    private func flushPendingSnapshot() {
        guard let task = snapshotTask else { return }
        task.cancel()
        snapshotTask = nil
        sendSnapshot()
    }

    private func sendSnapshot(forceStrings: Bool = false) {
        guard let model = controller else { return }
        let state = model.snapshot(includeStrings: forceStrings)
        send(SnapshotEnvelope(state: state))
    }

    private func send<T: Encodable>(_ message: T) {
        do {
            var bytes = try encoder.encode(message)
            bytes.append(0x0A)
            try writeOutput(bytes)
        } catch {
            if !(message is ProtocolErrorEnvelope) {
                send(ProtocolErrorEnvelope(error: "无法编码后台消息。"))
            }
        }
    }

    func shutdown() {
        snapshotTask?.cancel()
        snapshotTask = nil
        controller?.cancelAddingAccount()
        controller?.stopBackgroundUsageRefresh()
        for task in commands.values { task.cancel() }
        for continuation in pending.values { continuation.resume(throwing: CancellationError()) }
        pending.removeAll()
    }
}

private enum HostError: LocalizedError {
    case message(String)
    var errorDescription: String? { switch self { case let .message(value): value } }
}

@main
struct SwitcherHost {
    static func main() async {
        let host = Host()
        await Task.detached {
            while let line = readLine() { await host.accept(line) }
        }.value
        host.shutdown()
    }
}
