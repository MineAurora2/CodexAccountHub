import Foundation
import Testing
@testable import SwitcherCore

struct SubscriptionPresentationTests {
    private let fetchedAt = Date(timeIntervalSince1970: 1_700_000_000)
    private let activeUntil = Date(timeIntervalSince1970: 1_800_000_000)
    private let historicalUntil = Date(timeIntervalSince1970: 1_750_000_000)
    private let historicalChecked = Date(timeIntervalSince1970: 1_699_000_000)

    private func day(_ date: Date) -> String { "DAY(\(Int(date.timeIntervalSince1970)))" }
    private func timestamp(_ date: Date) -> String { "TS(\(Int(date.timeIntervalSince1970)))" }

    @Test func presentationCoversPendingFailureStalenessAndPlanVariants() {
        let idle = SubscriptionPresentation(state: .idle, historical: nil)
        #expect(idle.primary == .pending && idle.staleAfter == nil && !idle.needsUpdate(at: fetchedAt))
        #expect(idle.primaryText(at: fetchedAt, formatDay: day) == L10n.string("subscription_live_pending"))
        let idleDetail = idle.detailText(at: fetchedAt, formatDay: day, formatTimestamp: timestamp)
        #expect(idleDetail.contains(L10n.string("subscription_live_never_succeeded")))
        #expect(!idleDetail.contains("TS(") && !idleDetail.contains("DAY("))

        let historical = SubscriptionSnapshot(activeUntil: historicalUntil, lastChecked: historicalChecked)
        let failed = SubscriptionPresentation(state: .unavailable("Network timeout"), historical: historical)
        #expect(failed.primary == .pending && failed.requiresUpdateImmediately && failed.needsUpdate(at: fetchedAt))
        #expect(failed.primaryText(at: fetchedAt, formatDay: day) == "有效至 \(day(historicalUntil))（上次快照）")
        let failedDetail = failed.detailText(at: fetchedAt, formatDay: day, formatTimestamp: timestamp)
        #expect(failedDetail.contains(String(format: L10n.string("subscription_live_refresh_failed"), "Network timeout")))
        #expect(failedDetail.contains(String(format: L10n.string("subscription_live_history"), day(historicalUntil), timestamp(historicalChecked))))

        #expect(SubscriptionPresentation(state: .unavailable("timeout"), historical: nil)
            .primaryText(at: fetchedAt, formatDay: day) == "暂无有效期快照")
        #expect(SubscriptionPresentation(state: .idle, historical: historical)
            .primaryText(at: fetchedAt, formatDay: day) == "有效至 \(day(historicalUntil))（上次快照）")
        let live = LiveSubscription(activeUntil: activeUntil, planType: "plus", isActive: true, willRenew: true, isDelinquent: false, fetchedAt: fetchedAt)
        let paid = SubscriptionPresentation(state: .loaded(live), historical: nil)
        #expect(paid.primary == .activeUntil && paid.staleAfter == fetchedAt.addingTimeInterval(600))
        #expect(!paid.needsUpdate(at: fetchedAt.addingTimeInterval(599)))
        let freshPrimary = paid.primaryText(at: fetchedAt.addingTimeInterval(599), formatDay: day)
        #expect(freshPrimary == String(format: L10n.string("subscription_live_until"), day(activeUntil)))
        let freshDetail = paid.detailText(at: fetchedAt.addingTimeInterval(599), formatDay: day, formatTimestamp: timestamp)
        #expect(!freshDetail.contains(L10n.string("subscription_live_stale_hint")))
        #expect(freshDetail.components(separatedBy: timestamp(fetchedAt)).count - 1 == 1)

        let atDeadline = fetchedAt.addingTimeInterval(600)
        #expect(paid.needsUpdate(at: atDeadline))
        #expect(paid.primaryText(at: atDeadline, formatDay: day) == "有效至 \(day(activeUntil))（上次快照）")
        let staleDetail = paid.detailText(at: atDeadline, formatDay: day, formatTimestamp: timestamp)
        #expect(staleDetail.contains(L10n.string("subscription_live_stale_hint")))
        #expect(staleDetail.components(separatedBy: timestamp(fetchedAt)).count - 1 == 1)

        #expect(SubscriptionPresentation(state: .loaded(LiveSubscription(activeUntil: nil, planType: "Free", isActive: true, willRenew: false, isDelinquent: nil, fetchedAt: fetchedAt)), historical: nil).primary == .free)
        #expect(SubscriptionPresentation(state: .loaded(LiveSubscription(activeUntil: activeUntil, planType: "plus", isActive: false, willRenew: false, isDelinquent: true, fetchedAt: fetchedAt)), historical: nil).primary == .inactive)
        #expect(SubscriptionPresentation(state: .loaded(LiveSubscription(activeUntil: nil, planType: "team", isActive: true, willRenew: nil, isDelinquent: false, fetchedAt: fetchedAt)), historical: nil).primary == .active)

        let cachedPresentation = SubscriptionPresentation(state: .cached(live), historical: nil)
        #expect(cachedPresentation.requiresUpdateImmediately && cachedPresentation.isWaitingForRefresh && cachedPresentation.refreshError == nil)
        let cachedDetail = cachedPresentation.detailText(at: fetchedAt, formatDay: day, formatTimestamp: timestamp)
        #expect(cachedDetail.contains(L10n.string("subscription_refresh_pending")))
        #expect(!cachedDetail.contains(L10n.string("subscription_live_stale_hint")))
        #expect(cachedPresentation.primaryText(at: fetchedAt, formatDay: day)
            == "有效至 \(day(activeUntil))（上次快照）")
        #expect(cachedPresentation.detailText(at: fetchedAt, formatDay: day, formatTimestamp: timestamp)
            .contains(L10n.string("subscription_refresh_pending")))
    }
}
