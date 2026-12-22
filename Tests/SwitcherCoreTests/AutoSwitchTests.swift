import Foundation
import Testing
@testable import SwitcherCore

private func quota(_ five: Double?, weekly: Double = 90, reset: Double = 500, fiveReset: Double? = nil) -> WeeklyUsage {
    WeeklyUsage(remainingPercent: Int(weekly.rounded()), resetsAt: Date(timeIntervalSince1970: reset),
                fiveHourRemainingPercent: five.map { Int($0.rounded()) },
                fiveHourResetsAt: five == nil ? nil : (fiveReset ?? reset).mapDate,
                exactRemainingPercent: weekly, exactFiveHourRemainingPercent: five)
}
private extension Double { var mapDate: Date { Date(timeIntervalSince1970: self) } }

struct AutoSwitchPolicyTests {
    @Test func degradedTargetsAreExcludedBeforeEveryStrategyAndRestoredWhenUntagged() {
        let original = AccountProfile(id: UUID(), displayName: "current", email: nil, accountID: "a", createdAt: Date())
        var degraded = AccountProfile(id: UUID(), displayName: "degraded", email: nil, accountID: "b", createdAt: Date())
        let eligible = AccountProfile(id: UUID(), displayName: "eligible", email: nil, accountID: "c", createdAt: Date())
        degraded.tagIDs = [AccountCategory.degradedTagID]
        let usages = [original.id: quota(0), degraded.id: quota(100, reset: 100), eligible.id: quota(40, reset: 300)]
        for strategy in [AutoSwitchStrategy.quotaPriority, .resetPriority, .sequential] {
            let rules = AutoSwitchSettings(enabled: true, strategy: strategy)
            #expect(AutoSwitchPolicy.target(accounts: [original, degraded, eligible], currentID: original.id, usages: usages, settings: rules) == eligible.id)
            #expect(AutoSwitchPolicy.target(accounts: [original, degraded], currentID: original.id, usages: usages, settings: rules) == nil)
        }
        degraded.tagIDs = []
        #expect(AutoSwitchPolicy.target(accounts: [original, degraded, eligible], currentID: original.id, usages: usages, settings: .init(enabled: true)) == degraded.id)
        degraded.tagIDs = [UUID()]
        #expect(AutoSwitchPolicy.allowsAutomaticTarget(degraded))
    }
    @Test func defaultsAndLegacySettingsAndFractionalBoundary() throws {
        let settings = try JSONDecoder().decode(AppSettings.self, from: Data("{}".utf8))
        #expect(settings.autoSwitch == AutoSwitchSettings())
        #expect(!settings.autoSwitch.enabled && settings.autoSwitch.threshold == 5)
        #expect(throws: (any Error).self) {
            try JSONDecoder().decode(AutoSwitchSettings.self, from: Data(#"{"threshold":100}"#.utf8))
        }
        let rules = AutoSwitchSettings(enabled: true)
        #expect(AutoSwitchPolicy.requiresSwitch(quota(5), settings: rules))
        #expect(!AutoSwitchPolicy.isCandidate(quota(5), settings: rules))
        #expect(AutoSwitchPolicy.isCandidate(quota(5.01), settings: rules))
        for weekly in [0.0, 0.6, 0.99] {
            #expect(!AutoSwitchPolicy.isCandidate(quota(90, weekly: weekly), settings: rules))
            #expect(AutoSwitchPolicy.requiresSwitch(quota(90, weekly: weekly), settings: rules))
        }
        #expect(AutoSwitchPolicy.isCandidate(quota(90, weekly: 1), settings: rules))
        let normalized = try WeeklyUsageNormalizer.normalize([
            RateLimitWindow(usedPercent: 10, windowDurationMins: 300, resetsAt: 500),
            RateLimitWindow(usedPercent: 99.4, windowDurationMins: 10080, resetsAt: 600)
        ])
        #expect(normalized.remainingPercent == 1)
        #expect(!AutoSwitchPolicy.isCandidate(normalized, settings: rules))
        let fallback = AutoSwitchPolicy.reading(quota(nil, weekly: 40, reset: 123), settings: rules)
        #expect(fallback?.percent == 40 && fallback?.resetsAt == Date(timeIntervalSince1970: 123))
        var weeklyRules = rules; weeklyRules.window = .weekly
        #expect(AutoSwitchPolicy.reading(quota(70, weekly: 15), settings: weeklyRules)?.percent == 15)
        var zero = rules; zero.threshold = 0
        #expect(AutoSwitchPolicy.requiresSwitch(quota(0), settings: zero))
        #expect(AutoSwitchPolicy.isCandidate(quota(0.1), settings: zero))
        let legacy = #"{"remainingPercent":25,"resetsAt":0}"#
        let restored = try JSONDecoder().decode(WeeklyUsage.self, from: Data(legacy.utf8))
        #expect(AutoSwitchPolicy.reading(restored, settings: rules)?.percent == 25)
    }

    @Test func threeStrategiesTiesFallbackMissingResetAndCircularOrder() {
        let accounts = (0..<4).map { AccountProfile(id: UUID(), displayName: "\($0)", email: nil, accountID: "\($0)", createdAt: Date()) }
        let id = accounts.map(\.id)
        var values = [id[0]: quota(90), id[1]: quota(70, reset: 200), id[2]: quota(nil, weekly: 80, reset: 300), id[3]: quota(70, reset: 100)]
        var rules = AutoSwitchSettings(enabled: true)
        #expect(AutoSwitchPolicy.target(accounts: accounts, currentID: id[0], usages: values, settings: rules) == id[2])
        rules.strategy = .resetPriority
        #expect(AutoSwitchPolicy.target(accounts: accounts, currentID: id[0], usages: values, settings: rules) == id[3])
        values[id[1]] = quota(80, reset: 300)
        rules.strategy = .quotaPriority
        #expect(AutoSwitchPolicy.target(accounts: accounts, currentID: id[0], usages: values, settings: rules) == id[1])
        rules.strategy = .sequential
        #expect(AutoSwitchPolicy.target(accounts: accounts, currentID: id[3], usages: values, settings: rules) == id[0])
        values[id[0]] = quota(5); values[id[1]] = quota(1); values[id[2]] = quota(nil, weekly: 0)
        #expect(AutoSwitchPolicy.target(accounts: accounts, currentID: id[3], usages: values, settings: rules) == nil)
        rules.strategy = .resetPriority
        values[id[0]] = WeeklyUsage(remainingPercent: 80, resetsAt: .distantFuture, fiveHourRemainingPercent: 99)
        values[id[1]] = quota(50, reset: 500)
        #expect(AutoSwitchPolicy.target(accounts: accounts, currentID: id[3], usages: values, settings: rules) == id[1])
    }
}

@MainActor
struct AutoSwitchControllerTests {
    @Test func degradedHighQuotaIsSkippedAndRemovingTagRestoresAutomaticSwitch() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        try await f.model.organize(.init(action: "addTags", accountIDs: [f.profiles[1].id, f.profiles[2].id], tagIDs: [AccountCategory.degradedTagID]))
        await f.client.set("a", [quota(0)])
        await f.client.set("b", [quota(100)])
        await f.client.set("c", [quota(100)])
        f.gate.allowed = true
        await f.check()
        #expect(await f.desktop.calls.isEmpty)
        #expect(f.model.activeAccountID == f.profiles[0].id)
        #expect(f.model.automaticSwitchStatus?.contains("降智") == true)
        try await f.model.organize(.init(action: "removeTags", accountIDs: [f.profiles[2].id], tagIDs: [AccountCategory.degradedTagID]))
        await f.check()
        #expect(f.model.activeAccountID == f.profiles[2].id)
        #expect(await f.desktop.calls == ["close", "open"])
    }

    @Test func taggingCurrentAccountDoesNotForceSwitchAndManualSwitchRemainsAllowed() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        try await f.model.organize(.init(action: "addTags", accountIDs: f.profiles.map(\.id), tagIDs: [AccountCategory.degradedTagID]))
        await f.client.set("a", [quota(80)])
        f.gate.allowed = true
        await f.check()
        #expect(f.model.activeAccountID == f.profiles[0].id)
        #expect(await f.desktop.calls.isEmpty)
        await f.model.switchAccount(to: f.profiles[1].id)
        #expect(f.model.activeAccountID == f.profiles[1].id)
        #expect(await f.desktop.calls == ["close", "open"])
    }

    @Test func addingDegradedTagDuringProbeCancelsBeforeDesktopHandoff() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        await f.client.set("a", [quota(0)])
        await f.client.blockNextRead()
        f.gate.allowed = true
        f.model.requestAutomaticSwitchCheck()
        await f.client.waitForBlockedRead()
        let edit = Task { try await f.model.organize(.init(action: "addTags", accountIDs: [f.profiles[1].id, f.profiles[2].id], tagIDs: [AccountCategory.degradedTagID])) }
        for _ in 0..<10 { await Task.yield() }
        await f.client.releaseRead()
        try await edit.value
        await f.model.waitForAutomaticSwitchCheck()
        await f.check()
        #expect(await f.desktop.calls.isEmpty)
        #expect(f.model.activeAccountID == f.profiles[0].id)
    }

    @Test func taggingTargetWhileFinalPlatformGateWaitsPreventsHandoff() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        await f.client.set("a", [quota(0)])
        f.gate.allowed = true; f.gate.checks = 0
        var gateReached = false
        var release: CheckedContinuation<Void, Never>?
        f.gate.onCheck = { count in
            if count == 3 {
                await withCheckedContinuation { continuation in
                    release = continuation; gateReached = true
                }
            }
        }
        f.model.requestAutomaticSwitchCheck()
        while !gateReached { await Task.yield() }
        let edit = Task { try await f.model.organize(.init(action: "addTags", accountIDs: [f.profiles[1].id], tagIDs: [AccountCategory.degradedTagID])) }
        for _ in 0..<10 { await Task.yield() }
        release?.resume()
        try await edit.value
        await f.model.waitForAutomaticSwitchCheck()
        #expect(await f.desktop.calls.isEmpty)
        #expect(f.model.accounts.first(where: { $0.id == f.profiles[1].id })?.tagIDs?.contains(AccountCategory.degradedTagID) == true)
        #expect(f.model.activeAccountID == f.profiles[0].id)
    }
    @Test func quotaProbeNeverPublishesBusyStateAndManualEditCancelsIt() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        var busySnapshots = 0
        f.model.onChange = { if f.model.snapshot(includeStrings: false).isMutating { busySnapshots += 1 } }
        await f.client.blockNextRead()
        f.gate.allowed = true
        f.model.requestAutomaticSwitchCheck()
        await f.client.waitForBlockedRead()
        #expect(!f.model.isMutating)
        #expect(!f.model.snapshot(includeStrings: false).isMutating)
        f.model.refreshWeeklyUsage()
        let before = await f.client.totalReads
        await Task.yield()
        #expect(await f.client.totalReads == before)
        #expect(busySnapshots == 0)
        let edit = Task { try await f.model.setAccountNote(id: f.profiles[0].id, note: "manual edit") }
        // Yield so the edit cancels the blocked probe before its read is released.
        for _ in 0..<10 { await Task.yield() }
        await f.client.releaseRead()
        try await edit.value
        await f.model.waitForAutomaticSwitchCheck()
        #expect(f.model.accounts[0].note == "manual edit")
        #expect(await f.desktop.calls.isEmpty)
        #expect(!f.model.isMutating)
    }

    @Test func onlyActualAutomaticHandoffPublishesBusyState() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        await f.client.set("a", [quota(80)])
        var busy = false
        f.model.onChange = { busy = busy || f.model.snapshot(includeStrings: false).isMutating }
        f.gate.allowed = true
        await f.check()
        #expect(!busy)
        await f.client.set("a", [quota(0)])
        await f.check()
        #expect(busy)
        #expect(f.model.activeAccountID == f.profiles[1].id)
    }

    @Test func freshDecisionSwitchesAndFinishesTransactionWithoutSelfAwait() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        var finished = 0
        var started = 0
        f.model.onSwitchStarted = { started += 1; #expect(f.model.isSwitchingAccount) }
        f.model.onSwitchFinished = { finished += 1 }
        await f.client.set("a", [quota(5)])
        await f.client.set("b", [quota(80)])
        await f.client.set("c", [quota(60)])
        f.gate.allowed = true
        await f.check()
        #expect(f.model.activeAccountID == f.profiles[1].id)
        #expect(await f.desktop.calls == ["close", "open"])
        #expect(finished == 1)
        #expect(started == 1)
        #expect(!f.model.isSwitchingAccount)
        #expect(f.model.automaticSwitchStatus?.contains("已自动切换") == true)
        #expect(!f.model.isMutating)
    }

    @Test func cachedHighQuotaCannotChooseFailedCandidateAndEmptyNoticeIsDeduplicated() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        var notices: [String] = []
        f.model.onAutomationNotification = { title, message in notices.append(title + message) }
        await f.client.set("a", [quota(0)])
        await f.client.fail("b")
        await f.client.set("c", [quota(5)])
        f.gate.allowed = true
        await f.check(); await f.check()
        #expect(await f.desktop.calls.isEmpty)
        #expect(notices.count == 1 && notices[0].contains("无可用额度会话") && notices[0].contains("未知"))
        #expect(f.model.activeAccountID == f.profiles[0].id)
        await f.client.set("a", [quota(90)])
        await f.check()
        await f.client.set("a", [quota(0)])
        await f.check()
        #expect(notices.count == 2)
    }

    @Test func revalidationAndWeeklyFloorPreventInvalidSwitch() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        f.gate.allowed = true
        await f.client.set("a", [quota(1)])
        await f.client.set("b", [quota(95), quota(5)])
        await f.client.set("c", [quota(90, weekly: 0.6)])
        await f.check()
        #expect(await f.desktop.calls.isEmpty)
        #expect(f.model.automaticSwitchStatus?.contains("状态或额度已变化") == true)
        await f.client.set("b", [quota(nil, weekly: 75)])
        await f.check()
        #expect(f.model.activeAccountID == f.profiles[1].id)
    }

    @Test func absentDesktopBatchAndDisabledSettingsPreventSwitching() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        await f.client.set("a", [quota(0)])
        let before = await f.client.totalReads
        await f.check()
        #expect(await f.client.totalReads == before)
        f.gate.allowed = true
        f.model.automaticSwitchSuspended = true
        await f.check()
        #expect(await f.desktop.calls.isEmpty)
        f.model.automaticSwitchSuspended = false
        try await f.model.setAutoSwitchSettings(.init(enabled: false))
        await f.check()
        #expect(await f.desktop.calls.isEmpty)
    }

    @Test func failedSwitchBacksOffAndSignalsRecoveryCleanup() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        f.gate.allowed = true
        await f.client.set("a", [quota(0)])
        await f.desktop.failClose()
        var finished = 0, failures = 0
        f.model.onSwitchFinished = { finished += 1 }
        f.model.onAutomationNotification = { title, _ in if title == "自动切换失败" { failures += 1 } }
        await f.check()
        #expect(finished == 1 && failures == 1)
        await f.model.waitForWeeklyUsageRefresh()
        await f.check()
        #expect(await f.desktop.calls == ["close"])
        f.clock.advance(301)
        await f.check()
        #expect(await f.desktop.calls == ["close", "close"])
    }

    @Test func slowFullRefreshAndAutomaticChecksRemainSerial() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        await f.client.blockNextRead()
        f.model.refreshWeeklyUsage()
        await f.client.waitForBlockedRead()
        f.gate.allowed = true
        f.model.requestAutomaticSwitchCheck()
        f.model.requestAutomaticSwitchCheck()
        #expect(!f.model.isMutating)
        await f.client.releaseRead()
        await f.model.waitForWeeklyUsageRefresh()
        await f.model.waitForAutomaticSwitchCheck()
        #expect(!f.model.isMutating)
        #expect(await f.desktop.calls.isEmpty)
    }

    @Test func settingChangesWhilePlatformGateIsPendingCancelTheHandoff() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start()
        await f.client.set("a", [quota(0)])
        f.gate.allowed = true
        f.gate.checks = 0
        f.gate.onCheck = { count in
            if count == 3 { try? await f.model.setAutoSwitchSettings(.init(enabled: false)) }
        }
        await f.check()
        #expect(!f.model.settings.autoSwitch.enabled)
        #expect(await f.desktop.calls.isEmpty)
    }

    @Test func periodicDetectionDoesNotOverlapASlowActiveRead() async throws {
        let f = try AutoFixture(); defer { f.clean() }
        try await f.start(automaticInterval: .milliseconds(25))
        let before = await f.client.totalReads
        await f.client.blockNextRead()
        f.gate.allowed = true
        f.model.requestAutomaticSwitchCheck()
        await f.client.waitForBlockedRead()
        try await Task.sleep(for: .milliseconds(100))
        #expect(await f.client.totalReads == before + 1)
        await f.client.releaseRead()
        await f.model.waitForAutomaticSwitchCheck()
        #expect(await f.desktop.calls.isEmpty)
    }
}

private struct AutoFailure: Error {}
@MainActor private final class AutoGate {
    var allowed = false
    var checks = 0
    var onCheck: (@MainActor (Int) async -> Void)?
    func check() async -> Bool { checks += 1; await onCheck?(checks); return allowed }
}
private final class AutoClock: @unchecked Sendable {
    private let lock = NSLock(); private var offset: TimeInterval = 0
    func now() -> Date { lock.lock(); defer { lock.unlock() }; return Date().addingTimeInterval(offset) }
    func advance(_ seconds: TimeInterval) { lock.lock(); offset += seconds; lock.unlock() }
}
private actor AutoDesktop: DesktopControlling {
    var calls: [String] = []; var failing = false
    func failClose() { failing = true }
    func closeDesktop() throws { calls.append("close"); if failing { throw AutoFailure() } }
    func reopenDesktop() { calls.append("open") }
}
private actor AutoQuotaClient: AccountClient {
    var values: [String: [WeeklyUsage]] = [:]; var failed: Set<String> = []
    var totalReads = 0
    private var block = false
    private var blocked: CheckedContinuation<Void, Never>?
    private var waiters: [CheckedContinuation<Void, Never>] = []
    func set(_ id: String, _ readings: [WeeklyUsage]) { values[id] = readings; failed.remove(id) }
    func fail(_ id: String) { failed.insert(id) }
    func blockNextRead() { block = true }
    func waitForBlockedRead() async {
        if blocked != nil { return }
        await withCheckedContinuation { waiters.append($0) }
    }
    func releaseRead() { blocked?.resume(); blocked = nil }
    func readWeeklyUsage(profileHome: URL, expectedAccountID: String?) async throws -> WeeklyUsage {
        totalReads += 1
        if block {
            block = false
            await withCheckedContinuation { continuation in
                blocked = continuation
                for waiter in waiters { waiter.resume() }; waiters = []
            }
        }
        try Task.checkCancellation()
        let id = expectedAccountID ?? ""
        if failed.contains(id) { throw AutoFailure() }
        var queue = values[id] ?? [quota(80)]
        let result = queue[0]
        if queue.count > 1 { queue.removeFirst(); values[id] = queue }
        return result
    }
    func readIdentity(profileHome: URL) async throws -> AccountIdentity { try await CredentialIdentity().readIdentity(profileHome: profileHome) }
    func login(profileHome: URL) async throws -> AccountIdentity { throw AutoFailure() }
    func consumeResetCredit(profileHome: URL, creditID: String, idempotencyKey: String) async throws -> ResetCreditOutcome { .noCredit }
}
@MainActor private final class AutoFixture {
    let root: URL, active: URL, store: AccountStore
    let client = AutoQuotaClient(), desktop = AutoDesktop(), gate = AutoGate(), clock = AutoClock()
    let profiles: [AccountProfile]
    let model: AccountController
    init() throws {
        root = FileManager.default.temporaryDirectory.appending(path: "switcher-auto-switch-\(UUID())")
        active = root.appending(path: "active")
        try FileManager.default.createDirectory(at: active, withIntermediateDirectories: true)
        store = AccountStore(baseURL: root.appending(path: "store"), activeHomeURL: active)
        profiles = ["a", "b", "c"].map { AccountProfile(id: UUID(), displayName: $0, email: "\($0)@example.test", accountID: $0, createdAt: Date()) }
        let gate = gate, clock = clock
        model = AccountController(store: store, codex: client,
            switchService: SwitchService(desktop: desktop, store: store, codex: CredentialIdentity()),
            automaticSwitchAllowed: { await gate.check() }, automaticSwitchNow: { clock.now() })
    }
    func start(automaticInterval: Duration = .seconds(10000)) async throws {
        for profile in profiles {
            let data = try TestAuthFixture.authJSON(accountID: profile.accountID, email: profile.email)
            if profile.id == profiles[0].id {
                try data.write(to: active.appending(path: "auth.json"))
                try await store.seedActiveProfile(profile)
            } else {
                let home = try await store.createProfileDirectory(id: profile.id)
                try data.write(to: home.appending(path: "auth.json"))
                try await store.addProfile(profile)
            }
        }
        _ = try await store.updateSettings { $0.autoSwitch = .init(enabled: true) }
        await model.startBackgroundUsageRefresh(every: .seconds(10000), automaticSwitchEvery: automaticInterval)
        await model.waitForWeeklyUsageRefresh()
        await model.waitForAutomaticSwitchCheck()
    }
    func check() async { model.requestAutomaticSwitchCheck(); await model.waitForAutomaticSwitchCheck() }
    func clean() { model.stopBackgroundUsageRefresh(); try? FileManager.default.removeItem(at: root) }
}
