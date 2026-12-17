import Foundation
import Testing
@testable import SwitcherCore

@MainActor
struct AutomatedLoginTests {
    @Test func successVerifiesIdentityAndKeepsActiveCredential() async throws {
        let fixture = try AutomatedFixture(mode: .success)
        defer { fixture.clean() }
        let original = try TestAuthFixture.authJSON(accountID: "active", email: "active@example.test", accessToken: "fixture-active")
        try original.write(to: fixture.active.appending(path: "auth.json"))
        await fixture.model.start()
        let activeID = fixture.model.activeAccountID
        let id = try await fixture.model.addAutomatedAccount(expectedEmail: "NEW@example.test")
        #expect(fixture.model.accounts.contains { $0.id == id && $0.email == "new@example.test" })
        #expect(fixture.model.activeAccountID == activeID)
        #expect(try Data(contentsOf: fixture.active.appending(path: "auth.json")) == original)
        #expect(!fixture.model.isAddingAccount)
        let home = await fixture.store.profileHome(id: id)
        try Data(#"{"password":"fixture-only","secret":"fixture-only"}"#.utf8).write(to: home.appending(path: "login.json"))
        await fixture.model.removeAccount(id: id)
        #expect(!FileManager.default.fileExists(atPath: home.path))
    }

    @Test(arguments: [AutomatedClient.Mode.mismatch, .malformed, .missing, .failure])
    func failureDiscardsUnregisteredDirectory(mode: AutomatedClient.Mode) async throws {
        let fixture = try AutomatedFixture(mode: mode)
        defer { fixture.clean() }
        await fixture.model.start()
        do {
            _ = try await fixture.model.addAutomatedAccount(expectedEmail: "new@example.test")
            Issue.record("Unverified login must not be registered")
        } catch { }
        #expect(fixture.model.accounts.isEmpty)
        #expect(!fixture.model.isAddingAccount)
        let home = try #require(await fixture.client.home)
        #expect(!FileManager.default.fileExists(atPath: home.path))
    }

    @Test func cancellationCleansUpBeforeNextLoginAndBlocksOtherMutations() async throws {
        let fixture = try AutomatedFixture(mode: .blocking)
        defer { fixture.clean() }
        await fixture.model.start()
        let task = Task { try await fixture.model.addAutomatedAccount(expectedEmail: "new@example.test") }
        for _ in 0..<200 where await fixture.client.home == nil { try await Task.sleep(for: .milliseconds(5)) }
        #expect(fixture.model.isAddingAccount)
        do {
            _ = try await fixture.model.addAutomatedAccount(expectedEmail: "other@example.test")
            Issue.record("Concurrent login must be blocked")
        } catch let error as AccountStoreError { #expect(error == .accountOperationInProgress) }
        task.cancel()
        do { _ = try await task.value; Issue.record("Cancelled login must throw") } catch is CancellationError { }
        let home = try #require(await fixture.client.home)
        #expect(!FileManager.default.fileExists(atPath: home.path))
        #expect(!fixture.model.isAddingAccount)
        await fixture.client.setMode(.success)
        _ = try await fixture.model.addAutomatedAccount(expectedEmail: "new@example.test")
        #expect(fixture.model.accounts.count == 1)
    }

    @Test func duplicateDoesNotReplaceExistingAccount() async throws {
        let fixture = try AutomatedFixture(mode: .success)
        defer { fixture.clean() }
        await fixture.model.start()
        let first = try await fixture.model.addAutomatedAccount(expectedEmail: "new@example.test")
        try await fixture.model.setAccountNote(id: first, note: "Keep this note")
        do {
            _ = try await fixture.model.addAutomatedAccount(expectedEmail: "new@example.test")
            Issue.record("Duplicate account must fail")
        } catch let error as AccountStoreError { #expect(error == .duplicateAccount) }
        #expect(fixture.model.accounts.count == 1)
        #expect(fixture.model.accounts.first?.note == "Keep this note")
        let rejected = try #require(await fixture.client.home)
        #expect(!FileManager.default.fileExists(atPath: rejected.path))
    }
}

@MainActor
private struct AutomatedFixture {
    let root: URL
    let active: URL
    let store: AccountStore
    let client: AutomatedClient
    let model: AccountController
    init(mode: AutomatedClient.Mode) throws {
        root = FileManager.default.temporaryDirectory.appending(path: "switcher-automated-\(UUID())")
        active = root.appending(path: "active")
        try FileManager.default.createDirectory(at: active, withIntermediateDirectories: true)
        store = AccountStore(baseURL: root.appending(path: "store"), activeHomeURL: active)
        client = AutomatedClient(mode: mode)
        model = AccountController(store: store, codex: client,
            switchService: SwitchService(desktop: AutomatedDesktop(), store: store, codex: client))
    }
    func clean() { model.stopBackgroundUsageRefresh(); try? FileManager.default.removeItem(at: root) }
}

private struct AutomatedDesktop: DesktopControlling {
    func closeDesktop() async throws { }
    func reopenDesktop() async throws { }
}

actor AutomatedClient: AccountClient {
    enum Mode: Sendable { case success, mismatch, malformed, missing, failure, blocking }
    var mode: Mode
    private(set) var home: URL?
    init(mode: Mode) { self.mode = mode }
    func setMode(_ mode: Mode) { self.mode = mode }
    func login(profileHome: URL) async throws -> AccountIdentity {
        home = profileHome
        if mode == .blocking { try await Task.sleep(for: .seconds(60)) }
        if mode == .failure { throw CodexClientError.loginFailed("fixture-password must never surface") }
        if mode == .malformed {
            try Data("malformed".utf8).write(to: profileHome.appending(path: "auth.json"))
        } else if mode != .missing {
            try TestAuthFixture.authJSON(accountID: "new", email: "new@example.test", accessToken: "fixture-new")
                .write(to: profileHome.appending(path: "auth.json"))
        }
        return AccountIdentity(accountID: "new", email: mode == .mismatch ? "wrong@example.test" : "new@example.test")
    }
    func readIdentity(profileHome: URL) async throws -> AccountIdentity { try await CredentialIdentity().readIdentity(profileHome: profileHome) }
    func readWeeklyUsage(profileHome: URL, expectedAccountID: String?) async throws -> WeeklyUsage {
        WeeklyUsage(remainingPercent: 50, resetsAt: Date(timeIntervalSince1970: 2_000_000_000))
    }
    func consumeResetCredit(profileHome: URL, creditID: String, idempotencyKey: String) async throws -> ResetCreditOutcome { .nothingToReset }
}
