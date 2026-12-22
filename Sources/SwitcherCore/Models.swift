import Foundation

// Shared account and usage types for the Windows client.

extension String {
    @inline(__always)
    func equalsIgnoringCase(_ other: String) -> Bool {
        if self == other { return true }
        let lhs = utf8
        let rhs = other.utf8
        var a = lhs.startIndex
        var b = rhs.startIndex
        while a < lhs.endIndex, b < rhs.endIndex {
            let x = lhs[a]
            let y = rhs[b]
            if x >= 0x80 || y >= 0x80 {
                return caseInsensitiveCompare(other) == .orderedSame
            }
            let lx = (x >= 65 && x <= 90) ? x &+ 32 : x
            let ly = (y >= 65 && y <= 90) ? y &+ 32 : y
            if lx != ly { return false }
            lhs.formIndex(after: &a)
            rhs.formIndex(after: &b)
        }
        return a == lhs.endIndex && b == rhs.endIndex
    }

    @inline(__always)
    func trimmedFast() -> String {
        guard !isEmpty else { return self }
        if let first = utf8.first, first > 32, first < 127,
           let last = utf8.last, last > 32, last < 127 {
            return self
        }
        return trimmingCharacters(in: .whitespacesAndNewlines)
    }
}

public enum SwitcherVersion {
    public static let current = "0.2.20"
}

public struct AccountProfile: Codable, Identifiable, Equatable, Hashable, Sendable {
    public let id: UUID
    public var displayName: String
    public let email: String?
    public var accountID: String?
    public let createdAt: Date
    public var lastUsedAt: Date?
    public var tagIDs: [UUID]?
    public var groupID: UUID?
    public var note: String?

    public init(
        id: UUID,
        displayName: String,
        email: String?,
        accountID: String?,
        createdAt: Date,
        lastUsedAt: Date? = nil,
        note: String? = nil
    ) {
        self.id = id; self.displayName = displayName; self.email = email
        self.accountID = accountID; self.createdAt = createdAt; self.lastUsedAt = lastUsedAt
        self.note = note
    }

    private var normalizedNote: String? {
        guard let note else { return nil }
        let trimmed = note.trimmedFast()
        return trimmed.isEmpty ? nil : trimmed
    }

    private var nonEmptyEmail: String? {
        email.flatMap { $0.isEmpty ? nil : $0 }
    }

    public var preferredTitle: String {
        normalizedNote ?? nonEmptyEmail ?? displayName
    }

    public var labeledEmail: String? {
        normalizedNote == nil ? nil : nonEmptyEmail
    }

    public var confirmationTitle: String {
        normalizedNote ?? displayName
    }

    public var initials: String {
        var result = ""
        var inWord = false
        var count = 0
        var isAllASCII = true
        for character in displayName {
            if character.isWhitespace {
                inWord = false
            } else if !inWord {
                if let ascii = character.asciiValue {
                    let upper = (ascii >= 97 && ascii <= 122) ? ascii &- 32 : ascii
                    result.append(Character(UnicodeScalar(upper)))
                } else {
                    isAllASCII = false
                    result.append(character)
                }
                count += 1
                if count == 2 { break }
                inWord = true
            }
        }
        if result.isEmpty { return "?" }
        return isAllASCII ? result : result.uppercased()
    }
}

public struct AccountCategory: Codable, Equatable, Hashable, Sendable {
    public var id: UUID
    public var name: String
    public var builtIn: Bool
    public init(id: UUID = UUID(), name: String, builtIn: Bool = false) {
        self.id = id; self.name = name; self.builtIn = builtIn
    }
    public static let degradedTagID = UUID(uuidString: "00000000-0000-4000-8000-000000000001")!
    public static let builtInTags: [AccountCategory] = [
        ("00000000-0000-4000-8000-000000000001", "降智"),
        ("00000000-0000-4000-8000-000000000002", "满血"),
        ("00000000-0000-4000-8000-000000000007", "日抛"),
        ("00000000-0000-4000-8000-000000000008", "试用")
    ].map { id, name in
        AccountCategory(id: UUID(uuidString: id)!, name: name, builtIn: true)
    }

    // Retired built-ins are identified by their original IDs, not their names.
    static let retiredBuiltInTagIDs: Set<UUID> = [
        "00000000-0000-4000-8000-000000000003",
        "00000000-0000-4000-8000-000000000004",
        "00000000-0000-4000-8000-000000000005",
        "00000000-0000-4000-8000-000000000006",
        "00000000-0000-4000-8000-000000000009",
        "00000000-0000-4000-8000-000000000010"
    ].reduce(into: Set<UUID>()) { $0.insert(UUID(uuidString: $1)!) }
}

public struct AccountRegistry: Codable, Equatable, Sendable {
    public var activeAccountID: UUID?
    public var accounts: [AccountProfile]
    public var tags: [AccountCategory]
    public var groups: [AccountCategory]
    public init(activeAccountID: UUID?, accounts: [AccountProfile], tags: [AccountCategory] = AccountCategory.builtInTags, groups: [AccountCategory] = []) {
        self.activeAccountID = activeAccountID; self.accounts = accounts
        self.tags = tags; self.groups = groups
    }
    private enum CodingKeys: String, CodingKey { case activeAccountID, accounts, tags, groups }
    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        activeAccountID = try c.decodeIfPresent(UUID.self, forKey: .activeAccountID)
        accounts = try c.decode([AccountProfile].self, forKey: .accounts)
        tags = try c.decodeIfPresent([AccountCategory].self, forKey: .tags) ?? []
        groups = try c.decodeIfPresent([AccountCategory].self, forKey: .groups) ?? []
        for tag in AccountCategory.builtInTags {
            if let i = tags.firstIndex(where: { $0.id == tag.id }) { tags[i] = tag }
            else { tags.append(tag) }
        }
    }
    public static let empty = AccountRegistry(activeAccountID: nil, accounts: [])
}

public struct OrganizationChange: Codable, Sendable {
    public var action: String
    public var kind: String?
    public var categoryID: UUID?
    public var name: String?
    public var accountIDs: [UUID]?
    public var tagIDs: [UUID]?
    public var groupID: UUID?
    public var note: String?
    public init(action: String, kind: String? = nil, categoryID: UUID? = nil, name: String? = nil,
                accountIDs: [UUID]? = nil, tagIDs: [UUID]? = nil, groupID: UUID? = nil, note: String? = nil) {
        self.action = action; self.kind = kind; self.categoryID = categoryID; self.name = name
        self.accountIDs = accountIDs; self.tagIDs = tagIDs; self.groupID = groupID; self.note = note
    }
}

public struct OrganizationError: LocalizedError, Sendable {
    public let errorDescription: String?
    init(_ message: String) { errorDescription = message }
}

public enum StatusBarUsageWindow: String, Codable, CaseIterable, Identifiable, Sendable {
    case fiveHour
    case weekly

    public var id: String { rawValue }
}

public enum PopoverAccountRows: Int, Codable, CaseIterable, Sendable {
    case three = 3
    case five = 5
    case eight = 8
}

public struct AppSettings: Codable, Equatable, Sendable {
    public var showsMenuBarPercentage: Bool
    public var showsFiveHourUsage: Bool
    public var statusBarUsageWindow: StatusBarUsageWindow
    public var autoResetEnabled: Bool
    public var popoverAccountRows: PopoverAccountRows
    public var lowUsageThreshold: Int?
    public var autoSwitch: AutoSwitchSettings

    public static let lowUsageThresholdRange = 1...99

    public static let `default` = AppSettings(
        showsMenuBarPercentage: true,
        showsFiveHourUsage: true,
        statusBarUsageWindow: .fiveHour
    )

    public init(
        showsMenuBarPercentage: Bool = true,
        showsFiveHourUsage: Bool = true,
        statusBarUsageWindow: StatusBarUsageWindow = .fiveHour,
        autoResetEnabled: Bool = false,
        popoverAccountRows: PopoverAccountRows = .three,
        lowUsageThreshold: Int? = nil,
        autoSwitch: AutoSwitchSettings = .init()
    ) {
        self.showsMenuBarPercentage = showsMenuBarPercentage
        self.showsFiveHourUsage = showsFiveHourUsage
        self.statusBarUsageWindow = statusBarUsageWindow
        self.autoResetEnabled = autoResetEnabled
        self.popoverAccountRows = popoverAccountRows
        self.lowUsageThreshold = lowUsageThreshold
        self.autoSwitch = autoSwitch
    }

    public init(from decoder: any Decoder) throws {
        let container = try decoder.container(keyedBy: CodingKeys.self)
        showsMenuBarPercentage = try container.decodeIfPresent(
            Bool.self,
            forKey: .showsMenuBarPercentage
        ) ?? true
        showsFiveHourUsage = try container.decodeIfPresent(
            Bool.self,
            forKey: .showsFiveHourUsage
        ) ?? true
        statusBarUsageWindow = try container.decodeIfPresent(
            StatusBarUsageWindow.self,
            forKey: .statusBarUsageWindow
        ) ?? .fiveHour
        autoResetEnabled = try container.decodeIfPresent(
            Bool.self, forKey: .autoResetEnabled
        ) ?? false
        popoverAccountRows = try container.decodeIfPresent(
            PopoverAccountRows.self,
            forKey: .popoverAccountRows
        ) ?? .three
        lowUsageThreshold = try container.decodeIfPresent(Int.self, forKey: .lowUsageThreshold)
        autoSwitch = try container.decodeIfPresent(AutoSwitchSettings.self, forKey: .autoSwitch) ?? .init()
        if let lowUsageThreshold, !Self.lowUsageThresholdRange.contains(lowUsageThreshold) {
            throw DecodingError.dataCorruptedError(
                forKey: .lowUsageThreshold,
                in: container,
                debugDescription: "低额度提醒阈值必须为 1 至 99。"
            )
        }
    }
}

public struct WeeklyUsage: Codable, Equatable, Sendable {
    public let remainingPercent: Int
    public let resetsAt: Date
    public let fiveHourRemainingPercent: Int?
    public let fiveHourResetsAt: Date?
    public let resetCreditsRemaining: Int?
    public let resetCredits: [BankedResetCredit]?
    public let exactRemainingPercent: Double?
    public let exactFiveHourRemainingPercent: Double?

    public init(
        remainingPercent: Int,
        resetsAt: Date,
        fiveHourRemainingPercent: Int? = nil,
        fiveHourResetsAt: Date? = nil,
        resetCreditsRemaining: Int? = nil,
        resetCredits: [BankedResetCredit]? = nil,
        exactRemainingPercent: Double? = nil,
        exactFiveHourRemainingPercent: Double? = nil
    ) {
        self.remainingPercent = remainingPercent
        self.resetsAt = resetsAt
        self.fiveHourRemainingPercent = fiveHourRemainingPercent
        self.fiveHourResetsAt = fiveHourResetsAt
        self.resetCreditsRemaining = resetCreditsRemaining
        self.resetCredits = resetCredits
        self.exactRemainingPercent = exactRemainingPercent
        self.exactFiveHourRemainingPercent = exactFiveHourRemainingPercent
    }
}

public struct UsageCacheEntry: Codable, Equatable, Sendable {
    public let profileID: UUID
    public let usage: WeeklyUsage
    public let fetchedAt: Date

    public init(profileID: UUID, usage: WeeklyUsage, fetchedAt: Date) {
        self.profileID = profileID; self.usage = usage; self.fetchedAt = fetchedAt
    }
}

public struct UsageCache: Codable, Equatable, Sendable {
    public var entries: [UsageCacheEntry]

    public init(entries: [UsageCacheEntry]) { self.entries = entries }

    public static let empty = UsageCache(entries: [])
}

public enum UsageViewState: Equatable, Sendable {
    case idle
    case loaded(WeeklyUsage)
    case stale(WeeklyUsage, String)
    case unavailable(String)

    public var displayedUsage: WeeklyUsage? {
        switch self {
        case let .loaded(usage), let .stale(usage, _):
            usage
        case .idle, .unavailable:
            nil
        }
    }

    public var refreshError: String? {
        guard case let .stale(_, message) = self else { return nil }
        return message
    }
}

public struct AccountIdentity: Equatable, Sendable {
    public let accountID: String?
    public let email: String?

    public init(accountID: String?, email: String?) { self.accountID = accountID; self.email = email }

    public var suggestedDisplayName: String {
        guard let email, let localPart = email.split(separator: "@").first else {
            return "Codex 账号"
        }
        return String(localPart)
    }

    public func matches(_ profile: AccountProfile) -> Bool {
        if let expected = profile.accountID, let actual = accountID {
            guard expected == actual else { return false }
            if let expectedEmail = profile.email, let actualEmail = email {
                return expectedEmail.equalsIgnoringCase(actualEmail)
            }
            return true
        }
        // Known workspace IDs must never merge with an email-only profile.
        guard profile.accountID == nil, accountID == nil else { return false }
        if let expected = profile.email, let actual = email {
            return expected.equalsIgnoringCase(actual)
        }
        return false
    }
}

public enum SwitchStage: String, CaseIterable, Sendable {
    case closeDesktop
    case saveCurrentCredential
    case activateTargetCredential
    case verifyTargetIdentity
    case commitActiveAccountID
    case reopenDesktop
}

public struct OperationError: LocalizedError, Equatable, Sendable {
    public let stage: SwitchStage?
    public let titleKey: String
    public let messageKey: String?
    public let message: String
    public let underlyingDescription: String?

    public init(stage: SwitchStage?, titleKey: String, messageKey: String?, message: String, underlyingDescription: String?) {
        self.stage = stage; self.titleKey = titleKey; self.messageKey = messageKey
        self.message = message; self.underlyingDescription = underlyingDescription
    }

    public var errorDescription: String? {
        let title = L10n.string(titleKey)
        if let stage {
            return "\(title) (\(stage.rawValue)): \(message)"
        }
        return "\(title): \(message)"
    }

    public static func stage(_ stage: SwitchStage, _ error: any Error) -> OperationError {
        OperationError(
            stage: stage,
            titleKey: "switch_failed",
            messageKey: nil,
            message: error.localizedDescription,
            underlyingDescription: String(describing: error)
        )
    }
}

public enum AccountStoreError: LocalizedError, Equatable, Sendable {
    case profileNotFound
    case activeProfileMissing
    case activeCredentialMissing
    case activeCredentialMismatch
    case targetCredentialMissing
    case duplicateAccount
    case cannotRemoveActiveAccount
    case accountOperationInProgress
    case invalidUsageThreshold

    public var errorDescription: String? {
        switch self {
        case .profileNotFound:
            "找不到账号资料。"
        case .activeProfileMissing:
            "尚未配置当前账号。"
        case .activeCredentialMissing:
            "当前 Codex 的 auth.json 凭据文件不存在。"
        case .activeCredentialMismatch:
            "Codex 当前登录与切换器记录的账号不一致，已保留原有凭据。请先使用“登记当前登录账号”关联当前登录，再切换账号。"
        case .targetCredentialMissing:
            "所选账号没有保存的 auth.json 凭据文件。"
        case .duplicateAccount:
            "此账号已保存，请选择已有账号。"
        case .cannotRemoveActiveAccount:
            "无法移除当前账号。"
        case .accountOperationInProgress:
            "请等待当前账号操作完成。"
        case .invalidUsageThreshold:
            "低额度提醒阈值必须为 1% 至 99%。"
        }
    }
}

public enum CodexClientError: LocalizedError, Equatable, Sendable {
    case executableNotFound
    case processLaunchFailed(String)
    case malformedResponse
    case remoteError(code: Int?, message: String)
    case connectionClosed
    case connectionClosedWithDetails(String)
    case timeout
    case identityUnavailable
    case weeklyUsageUnavailable
    case loginFailed(String)

    public var errorDescription: String? {
        switch self {
        case .executableNotFound:
            "找不到 Codex 可执行文件。"
        case let .processLaunchFailed(message):
            "Codex 后台启动失败：\(message)"
        case .malformedResponse:
            "Codex 后台返回了无效的 JSON 数据。"
        case let .remoteError(code, message):
            code.map { "Codex 后台错误 \($0): \(message)" } ?? "Codex 后台错误：\(message)"
        case .connectionClosed:
            "Codex 后台已关闭连接。"
        case let .connectionClosedWithDetails(details):
            "Codex 后台已关闭连接：\(details)"
        case .timeout:
            "Codex 后台响应超时。"
        case .identityUnavailable:
            "Codex 未返回账号身份。"
        case .weeklyUsageUnavailable:
            "暂无可用的 Codex 每周用量。"
        case let .loginFailed(message):
            "Codex 登录失败：\(message)"
        }
    }
}
