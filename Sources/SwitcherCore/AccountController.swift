import Foundation

private enum UsageRefreshResult: Sendable {
    case success(UUID, WeeklyUsage)
    case failure(UUID, String)
}

@MainActor
open class AccountController {
    public var onWillChange: (@MainActor () -> Void)?
    public var onChange: (@MainActor () -> Void)?
    public var onLowUsage: (@MainActor (_ title: String, _ message: String) -> Void)?
    public var onAutomationNotification: (@MainActor (_ title: String, _ message: String) -> Void)?
    public var onSwitchFinished: (@MainActor () -> Void)?
    public var onSwitchStarted: (@MainActor () -> Void)?
    public private(set) var isSwitchingAccount = false
    public var automaticSwitchSuspended = false
    public private(set) var automaticSwitchStatus: String? {
        willSet { if newValue != automaticSwitchStatus { prepareForMutation() } }
        didSet { if automaticSwitchStatus != oldValue { finishMutation() } }
    }

    private var batchDepth = 0
    private var didSendWillChangeInBatch = false
    private var hasChangedInBatch = false

    public private(set) var accounts: [AccountProfile] = [] {
        willSet { if newValue != accounts { prepareForMutation() } }
        didSet { if accounts != oldValue { finishMutation() } }
    }
    public private(set) var tags = AccountCategory.builtInTags
    public private(set) var groups: [AccountCategory] = []
    public private(set) var activeAccountID: UUID? {
        willSet { if newValue != activeAccountID { prepareForMutation() } }
        didSet { if activeAccountID != oldValue { finishMutation() } }
    }
    public private(set) var usageStates: [UUID: UsageViewState] = [:] {
        willSet { if newValue != usageStates { prepareForMutation() } }
        didSet { if usageStates != oldValue { finishMutation() } }
    }
    public private(set) var subscriptionStates: [UUID: LiveSubscriptionState] = [:] {
        willSet { if newValue != subscriptionStates { prepareForMutation() } }
        didSet { if subscriptionStates != oldValue { finishMutation() } }
    }
    public private(set) var subscriptionSnapshots: [UUID: SubscriptionSnapshot] = [:] {
        willSet { if newValue != subscriptionSnapshots { prepareForMutation() } }
        didSet { if subscriptionSnapshots != oldValue { finishMutation() } }
    }
    public private(set) var settings: AppSettings = .default {
        willSet { if newValue != settings { prepareForMutation() } }
        didSet { if settings != oldValue { finishMutation() } }
    }
    public private(set) var isMutating = false {
        willSet { if newValue != isMutating { prepareForMutation() } }
        didSet { if isMutating != oldValue { finishMutation() } }
    }
    public private(set) var isAddingAccount = false {
        willSet { if newValue != isAddingAccount { prepareForMutation() } }
        didSet { if isAddingAccount != oldValue { finishMutation() } }
    }
    public var visibleError: OperationError? {
        willSet { if newValue != visibleError { prepareForMutation() } }
        didSet { if visibleError != oldValue { finishMutation() } }
    }
    public private(set) var activeIdentityConfirmed = true {
        willSet { if newValue != activeIdentityConfirmed { prepareForMutation() } }
        didSet { if activeIdentityConfirmed != oldValue { finishMutation() } }
    }

    private let store: AccountStore
    private let codex: any AccountClient
    private let subscriptionClient: (any SubscriptionClient)?
    private let switchService: any SwitchServicing
    private var subscriptionAuthAttempts: [UUID: Date] = [:]
    private var hasStarted = false
    private var startTask: Task<Void, Never>?
    private var usageRefreshTask: Task<Void, Never>?
    private var subscriptionRefreshTask: Task<Void, Never>?
    private var usageTeardownTask: Task<Void, Never>?
    private var backgroundPollTask: Task<Void, Never>?
    private var backgroundPollGeneration = UUID()
    private var isBackgroundUsageRefreshEnabled = false
    private var addAccountTask: Task<Void, Never>?
    private var settingsSaveTail: Task<Void, Never>?
    private var autoReset: AutoReset?
    private var resetExpiryTask: Task<Void, Never>?
    private var hasPendingResetCheck = false
    private let automaticSwitchAllowed: @MainActor @Sendable () async -> Bool
    private let automaticSwitchNow: @Sendable () -> Date
    private var automaticMonitor: Task<Void, Never>?
    private var automaticCheck: Task<Void, Never>?
    // Quota reads are background work. Only the credential handoff is a UI mutation.
    private var isCheckingAutomaticQuota = false
    private var automaticInterval: Duration = .seconds(60)
    private var pendingAutomaticCheck = false
    private var automaticRetryAt = Date.distantPast
    private var lastAutomaticNotice: String?

    public var resetExpiryLogURL: URL { store.resetExpiryLogURL }

    public init(
        store: AccountStore,
        codex: any AccountClient,
        switchService: any SwitchServicing,
        subscriptionClient: (any SubscriptionClient)? = nil,
        automaticSwitchAllowed: @escaping @MainActor @Sendable () async -> Bool = { false },
        automaticSwitchNow: @escaping @Sendable () -> Date = { Date() }
    ) {
        self.store = store
        self.codex = codex
        self.switchService = switchService
        self.subscriptionClient = subscriptionClient
        self.automaticSwitchAllowed = automaticSwitchAllowed
        self.automaticSwitchNow = automaticSwitchNow
    }

    private func prepareForMutation() {
        if batchDepth == 0 {
            onWillChange?()
        } else if !didSendWillChangeInBatch {
            didSendWillChangeInBatch = true
            onWillChange?()
        }
    }

    private func finishMutation() {
        if batchDepth == 0 {
            onChange?()
        } else {
            hasChangedInBatch = true
        }
    }

    private func withBatchedUpdates<T>(_ body: () throws -> T) rethrows -> T {
        batchDepth += 1
        defer {
            batchDepth -= 1
            if batchDepth == 0 {
                let changed = hasChangedInBatch
                didSendWillChangeInBatch = false
                hasChangedInBatch = false
                if changed { onChange?() }
            }
        }
        return try body()
    }

    public func text(_ key: String) -> String {
        L10n.string(key)
    }

    public func format(_ key: String, _ argument: String) -> String {
        String(format: text(key), argument)
    }

    public var activeRemainingPercent: Int? {
        activeQuotaReading?.percent
    }

    public var activeUsageWindow: StatusBarUsageWindow? {
        activeQuotaReading?.window
    }

    private var activeQuotaReading: (window: StatusBarUsageWindow, percent: Int)? {
        guard let activeAccountID else { return nil }
        guard let usage = usageStates[activeAccountID]?.displayedUsage else { return nil }
        return quotaReading(for: usage)
    }

    private func quotaReading(for usage: WeeklyUsage) -> (window: StatusBarUsageWindow, percent: Int) {
        if settings.statusBarUsageWindow == .fiveHour, let percent = usage.fiveHourRemainingPercent {
            return (.fiveHour, percent)
        }
        return (.weekly, usage.remainingPercent)
    }

    private func notifyIfLowUsage(for account: AccountProfile, previous: WeeklyUsage?) {
        guard !Task.isCancelled, account.id == activeAccountID,
              let threshold = settings.lowUsageThreshold,
              let previous, let current = usageStates[account.id]?.displayedUsage else { return }
        let now = quotaReading(for: current)
        let previousPercent: Int? = switch now.window {
        case .fiveHour: previous.fiveHourRemainingPercent
        case .weekly: previous.remainingPercent
        }
        guard let previousPercent, previousPercent > threshold, now.percent <= threshold else { return }

        let window = text(now.window == .fiveHour ? "five_hour" : "weekly")
        onLowUsage?(
            text("low_usage_title"),
            String(format: text("low_usage_message"), account.preferredTitle, "\(now.percent)%", window)
        )
    }

    public func start() async {
        if let startTask {
            await startTask.value
            return
        }
        guard !hasStarted else { return }
        hasStarted = true
        let task = Task { @MainActor [weak self] in
            guard let self else { return }
            await self.performStart()
        }
        startTask = task
        await task.value
        startTask = nil
    }

    private func performStart() async {
        isMutating = true
        defer { isMutating = false }
        do {
            let loadedSettings = try await store.loadSettings()
            let loadedRegistry = try await store.loadRegistry()
            withBatchedUpdates {
                settings = loadedSettings
                apply(loadedRegistry)
            }
            try await syncActiveIdentity()
            await refreshSubscriptionSnapshots()
            do {
                let cache = try await store.loadUsageCache()
                let cachedSubs = subscriptionClient != nil ? try await store.loadLiveSubscriptions() : [:]
                withBatchedUpdates {
                    apply(cache)
                    for (id, value) in cachedSubs {
                        subscriptionStates[id] = .cached(value)
                    }
                }
            } catch {
                reportError(error)
            }
            if settings.autoResetEnabled {
                try await beginAutoReset(event: "resumed")
            }
        } catch {
            reportError(error)
        }
    }

    public func refreshWeeklyUsage() {
        guard !isMutating, !isCheckingAutomaticQuota, usageRefreshTask == nil else { return }
        hasPendingResetCheck = false
        let teardown = usageTeardownTask
        usageRefreshTask = Task { [weak self] in
            guard let self else { return }
            await teardown?.value
            guard !Task.isCancelled else { self.usageRefreshTask = nil; return }
            await self.cancelLiveSubscriptionRefresh()
            await self.performWeeklyUsageRefresh()
            self.usageRefreshTask = nil
            self.completeRefreshCycle()
        }
    }

    public func waitForWeeklyUsageRefresh() async {
        await usageRefreshTask?.value
        await subscriptionRefreshTask?.value
        await usageTeardownTask?.value
    }

    private func refreshSubscriptionSnapshots() async {
        subscriptionSnapshots = await store.readSubscriptionSnapshots(
            for: accounts,
            activeAccountID: activeAccountID
        )
    }

    public func startBackgroundUsageRefresh(every interval: Duration = .seconds(300), automaticSwitchEvery: Duration = .seconds(60)) async {
        let generation = UUID()
        backgroundPollGeneration = generation
        isBackgroundUsageRefreshEnabled = true
        automaticInterval = automaticSwitchEvery
        backgroundPollTask?.cancel()
        backgroundPollTask = nil
        await start()
        guard !Task.isCancelled, isBackgroundUsageRefreshEnabled, backgroundPollGeneration == generation else { return }
        refreshWeeklyUsage()
        backgroundPollTask = Task { [weak self] in
            while !Task.isCancelled {
                do {
                    try await Task.sleep(for: interval)
                } catch {
                    return
                }
                guard !Task.isCancelled, let self,
                      self.isBackgroundUsageRefreshEnabled,
                      self.backgroundPollGeneration == generation else { return }
                self.refreshWeeklyUsage()
            }
        }
        configureAutomaticSwitchMonitor()
    }

    public func stopBackgroundUsageRefresh() {
        isBackgroundUsageRefreshEnabled = false
        automaticMonitor?.cancel(); automaticMonitor = nil
        automaticCheck?.cancel()
        pendingAutomaticCheck = false
        backgroundPollGeneration = UUID()
        hasPendingResetCheck = false
        backgroundPollTask?.cancel()
        backgroundPollTask = nil
        resetExpiryTask?.cancel()
        resetExpiryTask = nil
        subscriptionRefreshTask?.cancel()
        let usage = usageRefreshTask
        let subscription = subscriptionRefreshTask
        let previous = usageTeardownTask
        usage?.cancel()
        usageTeardownTask = Task { [weak self, codex] in
            await previous?.value
            await subscription?.value
            await usage?.value
            do { try await codex.stopUsageSessions() }
            catch { self?.reportError(error) }
        }
    }

    private func performWeeklyUsageRefresh() async {
        guard !Task.isCancelled else { return }
        do {
            try await syncActiveIdentity()
        } catch {
            reportError(error)
            for account in accounts {
                await observeResetExpiry(profile: account, usage: nil, error: error.localizedDescription)
            }
            return
        }
        guard !Task.isCancelled else { return }
        if subscriptionClient == nil {
            await refreshSubscriptionSnapshots()
        }
        let currentAccounts = accounts
        let homes = await store.profileHomes(for: currentAccounts.map(\.id))
        var cacheEntries: [UsageCacheEntry] = []
        cacheEntries.reserveCapacity(currentAccounts.count)
        await withTaskGroup(of: UsageRefreshResult.self) { group in
            for account in currentAccounts {
                guard let home = homes[account.id] else { continue }
                let expectedAccountID = account.accountID
                group.addTask { [codex] in
                    do {
                        try Task.checkCancellation()
                        return .success(
                            account.id,
                            try await codex.readWeeklyUsage(profileHome: home, expectedAccountID: expectedAccountID)
                        )
                    } catch {
                        return .failure(account.id, error.localizedDescription)
                    }
                }
            }
            for await result in group {
                guard !Task.isCancelled else { continue }
                switch result {
                case let .success(id, usage):
                    guard let account = accounts.first(where: { $0.id == id }) else { continue }
                    let previous = usageStates[id]?.displayedUsage
                    usageStates[id] = .loaded(usage)
                    let finalUsage = await observeResetExpiry(profile: account, usage: usage, error: nil) ?? usage
                    cacheEntries.append(UsageCacheEntry(profileID: id, usage: finalUsage, fetchedAt: Date()))
                    notifyIfLowUsage(for: account, previous: previous)
                case let .failure(id, message):
                    guard let account = accounts.first(where: { $0.id == id }) else { continue }
                    _ = await observeResetExpiry(profile: account, usage: nil, error: message)
                    if let cached = usageStates[id]?.displayedUsage {
                        usageStates[id] = .stale(cached, message)
                    } else {
                        usageStates[id] = .unavailable(message)
                    }
                }
            }
        }
        if !Task.isCancelled, !cacheEntries.isEmpty {
            do { try await store.cacheWeeklyUsage(cacheEntries) }
            catch { reportError(error) }
        }
        guard !Task.isCancelled, let subscriptionClient else { return }
        subscriptionRefreshTask = Task { [weak self] in
            guard let self else { return }
            await self.refreshLiveSubscriptions(using: subscriptionClient)
            self.subscriptionRefreshTask = nil
        }
    }

    private enum SubscriptionFetchOutcome: Sendable {
        case loaded(AccountProfile, LiveSubscription)
        case unauthenticated(AccountProfile)
        case cancelled
        case failed(AccountProfile, any Error)
    }

    private func refreshLiveSubscriptions(using client: any SubscriptionClient) async {
        let currentAccounts = accounts
        guard !currentAccounts.isEmpty, !Task.isCancelled else { return }
        let useParsed = client is LiveSubscriptionClient
        let (prepared, snapshots) = await store.prepareSubscriptionCredentials(
            for: currentAccounts,
            activeAccountID: activeAccountID,
            useParsed: useParsed
        )
        guard !Task.isCancelled else { return }
        let liveIDs = Set(accounts.map(\.id))
        var mergedSnapshots = subscriptionSnapshots.filter { liveIDs.contains($0.key) }
        for account in currentAccounts where liveIDs.contains(account.id) {
            mergedSnapshots[account.id] = snapshots[account.id]
        }
        subscriptionSnapshots = mergedSnapshots

        var initialOutcomes: [SubscriptionFetchOutcome] = []
        initialOutcomes.reserveCapacity(currentAccounts.count)
        await withTaskGroup(of: SubscriptionFetchOutcome.self) { group in
            for account in currentAccounts {
                let credential = prepared[account.id]
                group.addTask {
                    do {
                        try Task.checkCancellation()
                        let value = try await Self.fetchSubscription(
                            account: account,
                            credential: credential,
                            using: client
                        )
                        try Task.checkCancellation()
                        return .loaded(account, value)
                    } catch is CancellationError {
                        return .cancelled
                    } catch LiveSubscriptionError.unauthenticated {
                        return .unauthenticated(account)
                    } catch {
                        return Task.isCancelled ? .cancelled : .failed(account, error)
                    }
                }
            }
            for await outcome in group {
                if case .cancelled = outcome { continue }
                initialOutcomes.append(outcome)
            }
        }
        guard !Task.isCancelled else { return }

        var finalOutcomes: [SubscriptionFetchOutcome] = []
        finalOutcomes.reserveCapacity(initialOutcomes.count)
        var renewedSnapshots: [UUID: SubscriptionSnapshot?] = [:]
        for outcome in initialOutcomes {
            guard !Task.isCancelled else { return }
            switch outcome {
            case let .unauthenticated(account):
                do {
                    let renewed = try await renewInactiveSubscription(account, using: client)
                    renewedSnapshots[account.id] = await store.readSubscriptionSnapshot(
                        profile: account,
                        isActive: activeAccountID == account.id
                    )
                    finalOutcomes.append(.loaded(account, renewed))
                } catch is CancellationError {
                    return
                } catch {
                    finalOutcomes.append(.failed(account, error))
                }
            default:
                finalOutcomes.append(outcome)
            }
        }
        guard !Task.isCancelled else { return }

        let validAccountIDs = Dictionary(accounts.map { ($0.id, $0.accountID) }, uniquingKeysWith: { first, _ in first })
        var updatedStates = subscriptionStates
        var cacheUpdates: [(profile: AccountProfile, value: LiveSubscription)] = []
        cacheUpdates.reserveCapacity(finalOutcomes.count)
        let fallbackMessage = text("subscription_refresh_failed")

        for outcome in finalOutcomes {
            switch outcome {
            case let .loaded(account, value):
                guard let currentAccountID = validAccountIDs[account.id],
                      currentAccountID == account.accountID else { continue }
                updatedStates[account.id] = .loaded(value)
                cacheUpdates.append((profile: account, value: value))
            case let .failed(account, error):
                guard validAccountIDs.keys.contains(account.id) else { continue }
                let message = error is LiveSubscriptionError ? error.localizedDescription : fallbackMessage
                if let value = updatedStates[account.id]?.displayedSubscription {
                    updatedStates[account.id] = .stale(value, message)
                } else {
                    updatedStates[account.id] = .unavailable(message)
                }
            case .unauthenticated, .cancelled:
                break
            }
        }
        withBatchedUpdates {
            if !renewedSnapshots.isEmpty {
                var updatedSnapshots = subscriptionSnapshots.filter { validAccountIDs.keys.contains($0.key) }
                for (id, snapshot) in renewedSnapshots where validAccountIDs.keys.contains(id) {
                    updatedSnapshots[id] = snapshot
                }
                subscriptionSnapshots = updatedSnapshots
            }
            subscriptionStates = updatedStates
        }
        if !cacheUpdates.isEmpty {
            do { try await store.cacheLiveSubscriptions(cacheUpdates) }
            catch { reportError(error) }
        }
    }

    private static func fetchSubscription(
        account: AccountProfile,
        credential: AccountStore.PreparedSubscriptionCredential?,
        using client: any SubscriptionClient
    ) async throws -> LiveSubscription {
        switch credential {
        case let .parsed(parsed):
            guard let liveClient = client as? LiveSubscriptionClient else {
                throw LiveSubscriptionError.invalidCredential
            }
            return try await liveClient.readSubscription(
                parsed: parsed,
                expectedAccountID: account.accountID,
                expectedEmail: account.email
            )
        case let .raw(bytes):
            return try await client.readSubscription(
                credential: bytes,
                expectedAccountID: account.accountID,
                expectedEmail: account.email
            )
        case let .failure(error):
            throw error
        case nil:
            throw LiveSubscriptionError.invalidCredential
        }
    }

    private func renewInactiveSubscription(
        _ account: AccountProfile,
        using client: any SubscriptionClient
    ) async throws -> LiveSubscription {
        guard account.id != activeAccountID,
              subscriptionAuthAttempts[account.id].map({ Date().timeIntervalSince($0) >= 6 * 3_600 }) ?? true else {
            throw LiveSubscriptionError.unauthenticated
        }
        try Task.checkCancellation()
        guard try await store.permitsSubscriptionCredentialRenewal(profile: account) else {
            throw LiveSubscriptionError.unauthenticated
        }
        subscriptionAuthAttempts[account.id] = Date()
        do {
            let home = await store.profileHome(id: account.id)
            let identity = try await codex.refreshIdentity(profileHome: home)
            guard identity.matches(account) else { throw LiveSubscriptionError.invalidCredential }
            try Task.checkCancellation()
            let value: LiveSubscription
            if let liveClient = client as? LiveSubscriptionClient {
                let parsed = try await store.parsedSubscriptionCredential(profile: account, isActive: false)
                value = try await liveClient.readSubscription(
                    parsed: parsed,
                    expectedAccountID: account.accountID,
                    expectedEmail: account.email
                )
            } else {
                let credential = try await store.subscriptionCredential(profile: account, isActive: false)
                value = try await client.readSubscription(
                    credential: credential,
                    expectedAccountID: account.accountID,
                    expectedEmail: account.email
                )
            }
            subscriptionAuthAttempts.removeValue(forKey: account.id)
            return value
        } catch is CancellationError { throw CancellationError() }
        catch LiveSubscriptionError.invalidCredential { throw LiveSubscriptionError.invalidCredential }
        catch {
            if Task.isCancelled { throw CancellationError() }
            throw LiveSubscriptionError.unauthenticated
        }
    }

    public func switchAccount(to id: UUID) async {
        await cancelAutomaticQuotaCheck()
        guard !isMutating, !isAddingAccount else { return }
        isMutating = true
        defer { isMutating = false; refreshWeeklyUsage() }
        _ = await performSwitchAccount(to: id)
    }

    private func performSwitchAccount(to id: UUID) async -> Bool {
        isSwitchingAccount = true
        onSwitchStarted?()
        defer { isSwitchingAccount = false; onSwitchFinished?() }
        do {
            try await cancelUsageRefresh()
            try await syncActiveIdentity()
            guard id != activeAccountID else { return true }
            try await switchService.switchAccount(to: id)
            let registry = try await store.loadRegistry()
            withBatchedUpdates {
                apply(registry)
                activeIdentityConfirmed = true
            }
            await refreshSubscriptionSnapshots()
            return true
        } catch let error as OperationError {
            if error.stage == .reopenDesktop {
                do {
                    let registry = try await store.loadRegistry()
                    withBatchedUpdates {
                        apply(registry)
                        activeIdentityConfirmed = true
                    }
                } catch {
                    reportError(error)
                    return false
                }
                visibleError = OperationError(
                    stage: .reopenDesktop,
                    titleKey: "switched_reopen_title",
                    messageKey: "switched_reopen_message",
                    message: text("switched_reopen_message"),
                    underlyingDescription: error.underlyingDescription
                )
            } else {
                withBatchedUpdates {
                    if error.stage == .saveCurrentCredential { activeIdentityConfirmed = false }
                    visibleError = error
                }
            }
        } catch {
            reportError(error)
        }
        return false
    }

    public func addAccount() {
        guard !isMutating, !isAddingAccount else { return }
        withBatchedUpdates {
            visibleError = nil
            isAddingAccount = true
        }
        addAccountTask = Task { [weak self] in
            guard let self else { return }
            await self.performAddAccount()
            self.isAddingAccount = false
            self.addAccountTask = nil
        }
    }

    public func cancelAddingAccount() {
        addAccountTask?.cancel()
    }

    private func performAddAccount() async {
        await cancelAutomaticQuotaCheck()
        let id = UUID()
        do {
            let home = try await store.createProfileDirectory(id: id)
            try Task.checkCancellation()
            let identity = try await codex.login(profileHome: home)
            try Task.checkCancellation()
            let profile = AccountProfile(
                id: id,
                displayName: identity.suggestedDisplayName,
                email: identity.email,
                accountID: identity.accountID,
                createdAt: Date(),
                lastUsedAt: nil
            )
            try await store.addProfile(profile)
            let registry = try await store.loadRegistry()
            withBatchedUpdates { apply(registry) }
            await refreshSubscriptionSnapshots()
        } catch {
            let loginError = error
            do {
                try await store.discardUnregisteredProfile(id: id)
            } catch {
                reportError(NSError(domain: "CodexAccountSwitcher.Login", code: 1, userInfo: [
                    NSLocalizedDescriptionKey: "\(loginError.localizedDescription)；清理未完成的账号资料也失败了：\(error.localizedDescription)",
                ]))
                return
            }
            if !(loginError is CancellationError) { reportError(loginError) }
        }
    }

    /// Awaited login used by the Windows batch adapter. Secrets stay in that adapter.
    public func addAutomatedAccount(expectedEmail: String) async throws -> UUID {
        await cancelAutomaticQuotaCheck()
        guard !isMutating, !isAddingAccount else { throw AccountStoreError.accountOperationInProgress }
        isAddingAccount = true
        defer { isAddingAccount = false }
        let id = UUID()
        do {
            let home = try await store.createProfileDirectory(id: id)
            try Task.checkCancellation()
            let identity = try await codex.login(profileHome: home)
            try Task.checkCancellation()
            guard identity.email?.trimmingCharacters(in: .whitespacesAndNewlines).lowercased()
                == expectedEmail.trimmingCharacters(in: .whitespacesAndNewlines).lowercased() else {
                throw AutomatedLoginError.identityMismatch
            }
            guard let saved = try CredentialIdentity.read(from: home), saved.accountID == identity.accountID,
                  saved.email?.lowercased() == identity.email?.lowercased() else {
                throw AutomatedLoginError.invalidCredential
            }
            let profile = AccountProfile(id: id, displayName: identity.suggestedDisplayName,
                email: identity.email, accountID: identity.accountID, createdAt: Date(), lastUsedAt: nil)
            try await store.addProfile(profile)
            let registry = try await store.loadRegistry()
            withBatchedUpdates { apply(registry) }
            return id
        } catch {
            try await store.discardUnregisteredProfile(id: id)
            throw error
        }
    }

    public func registerCurrentAccount() async {
        await cancelAutomaticQuotaCheck()
        guard !isMutating, !isAddingAccount else { return }
        isMutating = true
        defer { isMutating = false; refreshWeeklyUsage() }
        do {
            try await cancelUsageRefresh()
            guard await store.activeCredentialExists() else { throw AccountStoreError.activeCredentialMissing }
            try await syncActiveIdentity()
            await refreshSubscriptionSnapshots()
            visibleError = nil
        } catch { reportError(error) }
    }

    public func removeAccount(id: UUID) async {
        await cancelAutomaticQuotaCheck()
        guard !isMutating, !isAddingAccount else { return }
        isMutating = true
        defer { isMutating = false; refreshWeeklyUsage() }
        do {
            try await cancelUsageRefresh()
            try await syncActiveIdentity()
            let home = await store.profileHome(id: id)
            try await store.removeAccount(id: id)
            try await codex.forgetUsageSession(profileHome: home)
            let registry = try await store.loadRegistry()
            withBatchedUpdates {
                apply(registry)
            }
        } catch {
            reportError(error)
        }
    }

    public func organize(_ change: OrganizationChange) async throws {
        await cancelAutomaticQuotaCheck()
        guard !isMutating, !isAddingAccount else { throw AccountStoreError.accountOperationInProgress }
        isMutating = true
        defer { isMutating = false; completePendingResetCheckIfNeeded() }
        let registry = try await store.organize(change)
        withBatchedUpdates { apply(registry); visibleError = nil }
    }

    public func setAccountNote(id: UUID, note: String) async throws {
        await cancelAutomaticQuotaCheck()
        guard !isMutating, !isAddingAccount else { throw AccountStoreError.accountOperationInProgress }
        isMutating = true
        defer { isMutating = false; completePendingResetCheckIfNeeded() }
        let registry = try await store.setAccountNote(id: id, note: note)
        withBatchedUpdates {
            apply(registry)
            visibleError = nil
        }
    }

    public func moveAccount(id: UUID, to targetID: UUID) async {
        await cancelAutomaticQuotaCheck()
        guard !isMutating, !isAddingAccount else { return }
        isMutating = true
        defer { isMutating = false; completePendingResetCheckIfNeeded() }
        do {
            let registry = try await store.moveAccount(id: id, to: targetID)
            withBatchedUpdates {
                apply(registry)
                visibleError = nil
            }
        } catch {
            reportError(error)
        }
    }

    public func setShowsMenuBarPercentage(_ enabled: Bool) async {
        await enqueueSettingsUpdate { $0.showsMenuBarPercentage = enabled }
    }

    public func setShowsFiveHourUsage(_ enabled: Bool) async {
        await enqueueSettingsUpdate { $0.showsFiveHourUsage = enabled }
    }

    public func setStatusBarUsageWindow(_ window: StatusBarUsageWindow) async {
        await enqueueSettingsUpdate { $0.statusBarUsageWindow = window }
    }

    public func setPopoverAccountRows(_ rows: PopoverAccountRows) async {
        await enqueueSettingsUpdate { $0.popoverAccountRows = rows }
    }

    public func setLowUsageThreshold(_ threshold: Int?) async throws {
        if let threshold, !AppSettings.lowUsageThresholdRange.contains(threshold) {
            throw AccountStoreError.invalidUsageThreshold
        }
        try await enqueueThrowingSettingsUpdate { $0.lowUsageThreshold = threshold }
    }

    public func setAutoResetEnabled(_ enabled: Bool) async {
        await enqueueSettingsUpdate({ $0.autoResetEnabled = enabled }) { [weak self] updated in
            guard let self else { return }
            self.resetExpiryTask?.cancel()
            self.resetExpiryTask = nil
            self.hasPendingResetCheck = false
            self.autoReset = nil
            if updated.autoResetEnabled {
                try await self.beginAutoReset(event: "enabled")
                self.refreshWeeklyUsage()
            } else {
                try await self.store.appendResetExpiryLog([ResetExpiryEvent(timestamp: Date(), event: "disabled")])
            }
        }
    }

    private func enqueueSettingsUpdate(
        _ mutate: @escaping @Sendable (inout AppSettings) -> Void,
        afterSave: (@MainActor (AppSettings) async throws -> Void)? = nil
    ) async {
        do {
            try await enqueueThrowingSettingsUpdate(mutate, afterSave: afterSave)
        } catch {
            reportError(error)
        }
    }

    private func enqueueThrowingSettingsUpdate(
        _ mutate: @escaping @Sendable (inout AppSettings) -> Void,
        afterSave: (@MainActor (AppSettings) async throws -> Void)? = nil
    ) async throws {
        let previous = settingsSaveTail
        let task = Task<Void, any Error> { @MainActor [weak self] in
            await previous?.value
            guard let self else { return }
            let updated = try await self.store.updateSettings(mutate)
            self.settings = updated
            try await afterSave?(updated)
        }
        settingsSaveTail = Task<Void, Never> {
            _ = try? await task.value
        }
        try await task.value
    }

    public func setAutoSwitchSettings(_ value: AutoSwitchSettings) async throws {
        guard value.isValid else { throw AccountStoreError.invalidUsageThreshold }
        try await enqueueThrowingSettingsUpdate({ $0.autoSwitch = value }) { [weak self] _ in
            guard let self else { return }
            self.lastAutomaticNotice = nil
            self.automaticRetryAt = .distantPast
            self.automaticSwitchStatus = value.enabled ? "等待自动切换检测。" : nil
            self.configureAutomaticSwitchMonitor()
        }
    }

    private func configureAutomaticSwitchMonitor() {
        automaticMonitor?.cancel(); automaticMonitor = nil
        guard settings.autoSwitch.enabled, isBackgroundUsageRefreshEnabled else { return }
        if automaticSwitchStatus == nil { automaticSwitchStatus = "等待客户端运行和额度检测。" }
        requestAutomaticSwitchCheck()
        let interval = automaticInterval
        automaticMonitor = Task { [weak self] in
            while !Task.isCancelled {
                do { try await Task.sleep(for: interval) } catch { return }
                guard let self, self.isBackgroundUsageRefreshEnabled, self.settings.autoSwitch.enabled else { return }
                self.requestAutomaticSwitchCheck()
            }
        }
    }

    public func requestAutomaticSwitchCheck() {
        guard settings.autoSwitch.enabled, isBackgroundUsageRefreshEnabled, automaticCheck == nil else { return }
        guard !isMutating, !isAddingAccount, !automaticSwitchSuspended, usageRefreshTask == nil else {
            pendingAutomaticCheck = true
            return
        }
        pendingAutomaticCheck = false
        automaticCheck = Task { [weak self] in
            guard let self else { return }
            await self.performAutomaticSwitchCheck()
            self.automaticCheck = nil
        }
    }

    public func waitForAutomaticSwitchCheck() async { await automaticCheck?.value }

    /// User operations take priority over a read-only quota probe. Never await the
    /// automatic task once it has entered its switch transaction (including itself).
    public func cancelAutomaticQuotaCheck() async {
        guard isCheckingAutomaticQuota, let task = automaticCheck else { return }
        task.cancel()
        await task.value
    }

    private func automationNotice(_ key: String, title: String, message: String) {
        guard key != lastAutomaticNotice else { return }
        lastAutomaticNotice = key
        onAutomationNotification?(title, message)
    }

    private func readAutomaticUsage(_ profile: AccountProfile) async throws -> WeeklyUsage {
        let home = await store.profileHome(id: profile.id)
        let usage: WeeklyUsage
        do { usage = try await codex.readWeeklyUsage(profileHome: home, expectedAccountID: profile.accountID) }
        catch {
            if Task.isCancelled { throw CancellationError() }
            if let prior = usageStates[profile.id]?.displayedUsage { usageStates[profile.id] = .stale(prior, "无法获取实时额度。") }
            else { usageStates[profile.id] = .unavailable("无法获取实时额度。") }
            throw error
        }
        try Task.checkCancellation()
        let final = await observeResetExpiry(profile: profile, usage: usage, error: nil) ?? usage
        usageStates[profile.id] = .loaded(final)
        try? await store.cacheWeeklyUsage(final, profileID: profile.id)
        return final
    }

    private func refreshAutomaticCandidates(excluding originalID: UUID) async -> ([UUID: WeeklyUsage], Int) {
        let candidates = accounts.filter { $0.id != originalID && AutoSwitchPolicy.allowsAutomaticTarget($0) }
        let homes = await store.profileHomes(for: candidates.map(\.id))
        var fresh: [UUID: WeeklyUsage] = [:]
        var unknown = 0
        await withTaskGroup(of: UsageRefreshResult.self) { group in
            for profile in candidates {
                guard let home = homes[profile.id] else { unknown += 1; continue }
                group.addTask { [codex] in
                    do {
                        try Task.checkCancellation()
                        return .success(profile.id, try await codex.readWeeklyUsage(profileHome: home, expectedAccountID: profile.accountID))
                    } catch { return .failure(profile.id, "无法获取实时额度。") }
                }
            }
            for await result in group {
                guard !Task.isCancelled else { group.cancelAll(); continue }
                switch result {
                case let .success(id, usage):
                    guard let profile = candidates.first(where: { $0.id == id }) else { continue }
                    let final = await observeResetExpiry(profile: profile, usage: usage, error: nil) ?? usage
                    usageStates[id] = .loaded(final)
                    fresh[id] = final
                case let .failure(id, message):
                    unknown += 1
                    if let prior = usageStates[id]?.displayedUsage { usageStates[id] = .stale(prior, message) }
                    else { usageStates[id] = .unavailable(message) }
                }
            }
        }
        try? await store.cacheWeeklyUsage(fresh.map { UsageCacheEntry(profileID: $0.key, usage: $0.value, fetchedAt: automaticSwitchNow()) })
        return (fresh, unknown)
    }

    private func performAutomaticSwitchCheck() async {
        guard automaticSwitchNow() >= automaticRetryAt, !automaticSwitchSuspended,
              !isMutating, !isAddingAccount, await automaticSwitchAllowed(), !Task.isCancelled,
              !isMutating, !isAddingAccount, !automaticSwitchSuspended,
              settings.autoSwitch.enabled, isBackgroundUsageRefreshEnabled else { return }
        guard usageRefreshTask == nil else { pendingAutomaticCheck = true; return }
        let configured = settings.autoSwitch
        isCheckingAutomaticQuota = true
        var attemptedSwitch = false
        defer {
            isCheckingAutomaticQuota = false
            if attemptedSwitch { isMutating = false }
            if attemptedSwitch { refreshWeeklyUsage() }
        }
        do {
            await usageTeardownTask?.value
            await cancelLiveSubscriptionRefresh()
            try Task.checkCancellation()
            try await syncActiveIdentity()
            guard activeIdentityConfirmed, let original = accounts.first(where: { $0.id == activeAccountID }) else { return }
            let current = try await readAutomaticUsage(original)
            guard settings.autoSwitch == configured, !automaticSwitchSuspended else { return }
            guard AutoSwitchPolicy.reading(current, settings: configured) != nil else { throw CodexClientError.weeklyUsageUnavailable }
            guard AutoSwitchPolicy.requiresSwitch(current, settings: configured) else {
                lastAutomaticNotice = nil
                automaticSwitchStatus = "当前账号额度充足。"
                return
            }
            automaticSwitchStatus = "当前账号额度不足，正在检查可用账号。"
            let (fresh, unknown) = await refreshAutomaticCandidates(excluding: original.id)
            try Task.checkCancellation()
            guard settings.autoSwitch == configured, !automaticSwitchSuspended,
                  activeAccountID == original.id, await automaticSwitchAllowed() else { return }
            guard settings.autoSwitch == configured, !automaticSwitchSuspended else { return }
            guard let targetID = AutoSwitchPolicy.target(accounts: accounts, currentID: original.id, usages: fresh, settings: configured),
                  let target = accounts.first(where: { $0.id == targetID }) else {
                let window = configured.window == .fiveHour ? "5 小时（缺失时回退每周）" : "每周"
                let message = "没有符合条件的可用账号：\(window)剩余额度须高于 \(configured.threshold)%，有 5 小时额度的账号周剩余还须至少为 1%；带「降智」标签的账号不参与自动切换。"
                    + (unknown > 0 ? "\(unknown) 个账号额度查询失败或身份无效，额度未知。" : "")
                automaticSwitchStatus = "无可用额度会话。" + message
                automationNotice("empty-\(original.id)", title: "无可用额度会话", message: message)
                return
            }
            lastAutomaticNotice = nil
            // Re-read both ends immediately before credential handoff. Never select from a cache.
            let verifiedTarget = try await readAutomaticUsage(target)
            let verifiedCurrent = try await readAutomaticUsage(original)
            try await syncActiveIdentity()
            guard settings.autoSwitch == configured, activeAccountID == original.id,
                  !automaticSwitchSuspended, !Task.isCancelled, isBackgroundUsageRefreshEnabled,
                  AutoSwitchPolicy.isCandidate(verifiedTarget, settings: configured),
                  AutoSwitchPolicy.requiresSwitch(verifiedCurrent, settings: configured),
                  await automaticSwitchAllowed() else {
                if settings.autoSwitch == configured { automaticSwitchStatus = "账号状态或额度已变化，等待下次检测。" }
                return
            }
            guard settings.autoSwitch == configured, activeAccountID == original.id,
                  !automaticSwitchSuspended, !Task.isCancelled, !isMutating, !isAddingAccount,
                  let latestTarget = accounts.first(where: { $0.id == targetID }),
                  AutoSwitchPolicy.allowsAutomaticTarget(latestTarget) else { return }
            isCheckingAutomaticQuota = false
            isMutating = true
            automaticSwitchStatus = "正在自动切换到 \(target.preferredTitle)…"
            attemptedSwitch = true
            if await performSwitchAccount(to: targetID) {
                automaticSwitchStatus = "已自动切换到 \(target.preferredTitle)。"
                onAutomationNotification?("账号已自动切换", "已切换到 \(target.preferredTitle)，会话恢复遵循自动继续设置。")
            } else {
                automaticRetryAt = automaticSwitchNow().addingTimeInterval(300)
                automaticSwitchStatus = "自动切换失败，5 分钟后重新检测。请检查客户端和账号状态。"
                automationNotice("failure-\(original.id)", title: "自动切换失败", message: automaticSwitchStatus!)
            }
        } catch is CancellationError { }
        catch {
            guard settings.autoSwitch == configured else { return }
            automaticSwitchStatus = "自动切换检测失败，额度未知；下次检测时重试。"
            automationNotice("query-failure-\(activeAccountID?.uuidString ?? "unknown")", title: "自动切换检测失败",
                             message: "无法确认当前账号或候选账号的实时额度，本次不切换。请检查网络及登录状态。")
        }
    }

    private func beginAutoReset(event: String) async throws {
        let history = try await store.loadResetExpiryLog()
        guard settings.autoResetEnabled else { return }
        try await store.appendResetExpiryLog([ResetExpiryEvent(timestamp: Date(), event: event)])
        guard settings.autoResetEnabled else { return }
        autoReset = AutoReset(history: history)
    }

    @discardableResult
    private func observeResetExpiry(profile: AccountProfile, usage: WeeklyUsage?, error: String? = nil) async -> WeeklyUsage? {
        guard settings.autoResetEnabled else { return usage }
        if autoReset == nil {
            autoReset = AutoReset(history: (try? await store.loadResetExpiryLog()) ?? [])
        }
        guard var tracker = autoReset else { return usage }
        let events = tracker.observe(profile: profile, usage: usage, error: error, at: Date())
        autoReset = tracker
        var latestUsage = usage
        do {
            try await store.appendResetExpiryLog(events)
            for checkpoint in events where checkpoint.decision == "attempt" {
                guard settings.autoResetEnabled, autoReset?.generation == tracker.generation,
                      !Task.isCancelled else { return latestUsage }
                guard let creditID = checkpoint.creditID, let expiry = checkpoint.expiresAt,
                      expiry > Date(),
                      latestUsage?.resetCredits?.contains(where: { $0.id == creditID && $0.status == "available" }) == true
                else { continue }
                let key = UUID().uuidString
                let attempt = ResetExpiryEvent(resetAttempted: true, timestamp: Date(), event: "reset_attempt",
                    profileID: profile.id, account: profile.displayName, usage: latestUsage,
                    creditID: creditID, expiresAt: expiry, checkpointMinutes: checkpoint.checkpointMinutes,
                    scheduledAt: checkpoint.scheduledAt, idempotencyKey: key)
                // Persist intent before network mutation so interrupted attempts are never replayed.
                try await store.appendResetExpiryLog([attempt])
                autoReset?.recordAttempt(attempt)
                var result = ResetExpiryEvent(resetAttempted: true, timestamp: Date(), event: "reset_result",
                    profileID: profile.id, account: profile.displayName, creditID: creditID,
                    expiresAt: expiry, checkpointMinutes: checkpoint.checkpointMinutes, idempotencyKey: key)
                let home = await store.profileHome(id: profile.id)
                do {
                    try Task.checkCancellation()
                    guard settings.autoResetEnabled, autoReset?.generation == tracker.generation else { return latestUsage }
                    result.outcome = try await codex.consumeResetCredit(profileHome: home, creditID: creditID, idempotencyKey: key)
                } catch {
                    result.timestamp = Date()
                    result.error = error.localizedDescription
                    try? await store.appendResetExpiryLog([result])
                    reportError(AutoResetError(message: "\(profile.displayName) · \(creditID): \(error.localizedDescription)"))
                    continue
                }
                result.timestamp = Date()
                try await store.appendResetExpiryLog([result])
                autoReset?.recordAttempt(result)
                guard result.outcome != .nothingToReset else { continue }
                var readback: WeeklyUsage?
                do {
                    let refreshed = try await codex.readWeeklyUsage(
                        profileHome: home,
                        expectedAccountID: profile.accountID
                    )
                    readback = refreshed
                    if result.outcome == .reset {
                        guard let credits = refreshed.resetCredits,
                              !credits.contains(where: { $0.id == creditID && $0.status == "available" }) else {
                            throw AutoResetError(message: "\(profile.displayName) · \(creditID)：重置返回成功，但用量查询未确认重置额度已消耗。")
                        }
                    }
                    try await store.appendResetExpiryLog([ResetExpiryEvent(timestamp: Date(), event: "reset_verified",
                        profileID: profile.id, account: profile.displayName, usage: refreshed,
                        creditID: creditID, expiresAt: expiry, idempotencyKey: key, outcome: result.outcome)])
                    latestUsage = refreshed
                    autoReset?.updateUsage(refreshed, profileID: profile.id)
                    usageStates[profile.id] = .loaded(refreshed)
                    try await store.cacheWeeklyUsage(refreshed, profileID: profile.id)
                } catch {
                    let message = error.localizedDescription
                    try? await store.appendResetExpiryLog([ResetExpiryEvent(timestamp: Date(), event: "reset_verification_failed",
                        profileID: profile.id, account: profile.displayName, usage: readback, error: message,
                        creditID: creditID, expiresAt: expiry, idempotencyKey: key, outcome: result.outcome)])
                    reportError(error)
                    if error as? CodexClientError == .identityUnavailable {
                        return latestUsage
                    }
                }
            }
        } catch {
            reportError(error)
        }
        return latestUsage
    }

    private func completeRefreshCycle() {
        if pendingAutomaticCheck { requestAutomaticSwitchCheck() }
        let pendingReset = hasPendingResetCheck
        hasPendingResetCheck = false
        guard isBackgroundUsageRefreshEnabled, settings.autoResetEnabled else { return }
        if pendingReset,
           let next = autoReset?.nextCheckpoint(accountIDs: Set(accounts.map(\.id))),
           next <= Date() {
            refreshWeeklyUsage()
            return
        }
        scheduleResetExpiryCheck()
    }

    private func completePendingResetCheckIfNeeded() {
        guard hasPendingResetCheck else { return }
        completeRefreshCycle()
    }

    private func scheduleResetExpiryCheck() {
        resetExpiryTask?.cancel()
        resetExpiryTask = nil
        guard isBackgroundUsageRefreshEnabled, settings.autoResetEnabled,
              let date = autoReset?.nextCheckpoint(accountIDs: Set(accounts.map(\.id))) else { return }
        let delay = max(0, date.timeIntervalSinceNow)
        resetExpiryTask = Task { [weak self] in
            do { try await Task.sleep(for: .seconds(delay)) }
            catch { return }
            guard !Task.isCancelled, let self else { return }
            self.resetExpiryTask = nil
            guard self.isBackgroundUsageRefreshEnabled, self.settings.autoResetEnabled else { return }
            if self.isMutating || self.isCheckingAutomaticQuota || self.usageRefreshTask != nil {
                self.hasPendingResetCheck = true
            } else {
                self.refreshWeeklyUsage()
            }
        }
    }

    public func dismissError() {
        visibleError = nil
    }

    private func cancelUsageRefresh() async throws {
        usageRefreshTask?.cancel()
        await cancelLiveSubscriptionRefresh()
        await usageRefreshTask?.value
        try await codex.stopUsageSessions()
    }

    private func cancelLiveSubscriptionRefresh() async {
        subscriptionRefreshTask?.cancel()
        await subscriptionRefreshTask?.value
    }

    private func apply(_ registry: AccountRegistry) {
        let validIDs = Set(registry.accounts.map(\.id))
        tags = registry.tags
        groups = registry.groups
        accounts = registry.accounts
        if activeAccountID != registry.activeAccountID { lastAutomaticNotice = nil }
        activeAccountID = registry.activeAccountID
        usageStates = usageStates.filter { validIDs.contains($0.key) }
        subscriptionStates = subscriptionStates.filter { validIDs.contains($0.key) }
        subscriptionSnapshots = subscriptionSnapshots.filter { validIDs.contains($0.key) }
    }

    private func apply(_ cache: UsageCache) {
        let validAccountIDs = Set(accounts.map(\.id))
        var updated = usageStates
        for entry in cache.entries where validAccountIDs.contains(entry.profileID) {
            updated[entry.profileID] = .loaded(entry.usage)
        }
        usageStates = updated
    }

    private func syncActiveIdentity() async throws {
        do {
            let registry = try await store.syncActiveCredential(beforeUpdatingProfile: { [codex] home in
                try await codex.stopUsageSession(profileHome: home)
            })
            withBatchedUpdates {
                apply(registry)
                activeIdentityConfirmed = activeAccountID != nil || accounts.isEmpty
            }
        } catch {
            withBatchedUpdates {
                activeAccountID = nil
                activeIdentityConfirmed = false
            }
            throw error
        }
    }

    public func reportError(_ error: any Error) {
        visibleError = OperationError(
            stage: nil,
            titleKey: "operation_failed",
            messageKey: nil,
            message: error.localizedDescription,
            underlyingDescription: String(describing: error)
        )
    }
}

private struct AutoResetError: LocalizedError {
    let message: String
    var errorDescription: String? { message }
}

public enum AutomatedLoginError: Error, Sendable {
    case identityMismatch
    case invalidCredential
}
