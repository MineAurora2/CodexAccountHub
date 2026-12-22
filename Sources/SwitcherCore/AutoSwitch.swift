import Foundation

public enum AutoSwitchStrategy: String, Codable, Sendable {
    case quotaPriority, resetPriority, sequential
}

public struct AutoSwitchSettings: Codable, Equatable, Sendable {
    public var enabled: Bool
    public var window: StatusBarUsageWindow
    public var threshold: Int
    public var strategy: AutoSwitchStrategy
    public init(enabled: Bool = false, window: StatusBarUsageWindow = .fiveHour,
                threshold: Int = 5, strategy: AutoSwitchStrategy = .quotaPriority) {
        self.enabled = enabled; self.window = window; self.threshold = threshold; self.strategy = strategy
    }
    public var isValid: Bool { (0...99).contains(threshold) }
    public init(from decoder: any Decoder) throws {
        let c = try decoder.container(keyedBy: CodingKeys.self)
        enabled = try c.decodeIfPresent(Bool.self, forKey: .enabled) ?? false
        window = try c.decodeIfPresent(StatusBarUsageWindow.self, forKey: .window) ?? .fiveHour
        threshold = try c.decodeIfPresent(Int.self, forKey: .threshold) ?? 5
        strategy = try c.decodeIfPresent(AutoSwitchStrategy.self, forKey: .strategy) ?? .quotaPriority
        guard isValid else {
            throw DecodingError.dataCorruptedError(forKey: .threshold, in: c, debugDescription: "自动切换阈值必须为 0 至 99。")
        }
    }
}

public enum AutoSwitchPolicy {
    public static func allowsAutomaticTarget(_ account: AccountProfile) -> Bool {
        !(account.tagIDs ?? []).contains(AccountCategory.degradedTagID)
    }
    public struct Reading: Sendable {
        public let percent: Double
        public let resetsAt: Date?
        public let weeklyBlocked: Bool
    }
    public static func reading(_ usage: WeeklyUsage, settings: AutoSwitchSettings) -> Reading? {
        let weekly = usage.exactRemainingPercent ?? Double(usage.remainingPercent)
        let five = usage.exactFiveHourRemainingPercent ?? usage.fiveHourRemainingPercent.map(Double.init)
        let usesFive = settings.window == .fiveHour && five != nil
        let percent = usesFive ? five! : weekly
        guard percent.isFinite, weekly.isFinite else { return nil }
        return Reading(percent: min(100, max(0, percent)), resetsAt: usesFive ? usage.fiveHourResetsAt : usage.resetsAt,
                       weeklyBlocked: five != nil && weekly < 1)
    }
    public static func requiresSwitch(_ usage: WeeklyUsage, settings: AutoSwitchSettings) -> Bool {
        guard let value = reading(usage, settings: settings) else { return false }
        return value.weeklyBlocked || value.percent <= Double(settings.threshold)
    }
    public static func isCandidate(_ usage: WeeklyUsage, settings: AutoSwitchSettings) -> Bool {
        guard let value = reading(usage, settings: settings) else { return false }
        return !value.weeklyBlocked && value.percent > Double(settings.threshold)
    }
    public static func target(accounts: [AccountProfile], currentID: UUID, usages: [UUID: WeeklyUsage],
                              settings: AutoSwitchSettings) -> UUID? {
        let eligible = accounts.enumerated().compactMap { index, account -> (Int, UUID, Reading)? in
            guard account.id != currentID, allowsAutomaticTarget(account),
                  let usage = usages[account.id], isCandidate(usage, settings: settings),
                  let value = reading(usage, settings: settings) else { return nil }
            return (index, account.id, value)
        }
        if settings.strategy == .sequential {
            let index = accounts.firstIndex { $0.id == currentID } ?? -1
            return (eligible.first { $0.0 > index } ?? eligible.first)?.1
        }
        return eligible.sorted { lhs, rhs in
            let lDate = lhs.2.resetsAt ?? .distantFuture, rDate = rhs.2.resetsAt ?? .distantFuture
            if settings.strategy == .quotaPriority {
                if lhs.2.percent != rhs.2.percent { return lhs.2.percent > rhs.2.percent }
                if lDate != rDate { return lDate < rDate }
            } else {
                if lDate != rDate { return lDate < rDate }
                if lhs.2.percent != rhs.2.percent { return lhs.2.percent > rhs.2.percent }
            }
            return lhs.0 < rhs.0
        }.first?.1
    }
}
