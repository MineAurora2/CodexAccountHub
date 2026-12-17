import Foundation
import Testing
@testable import SwitcherCore

private let fixtureExecutable: String? = {
    if let explicit = ProcessInfo.processInfo.environment["SWITCHER_TEST_RPC_EXE"], !explicit.isEmpty {
        return explicit
    }
    return nil
}()

@Suite(.enabled(if: fixtureExecutable != nil))
struct CodexClientTransportTests {
    @Test(.enabled(if: ProcessInfo.processInfo.environment["SWITCHER_TEST_INSTALLED_CLI"] != nil))
    func installedCliUsesOnlyAnIsolatedEmptyHome() async throws {
        let home = try fixtureHome("installed-cli")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = CodexClient(locator: .init(explicitURL: URL(fileURLWithPath:
            ProcessInfo.processInfo.environment["SWITCHER_TEST_INSTALLED_CLI"]!)))
        do { _ = try await client.readIdentity(profileHome: home); Issue.record("An isolated home must not have a login.") }
        catch { #expect(error as? CodexClientError == .identityUnavailable) }
        #expect(!FileManager.default.fileExists(atPath: home.appendingPathComponent("auth.json").path))
    }

    @Test func parsesIdentityAndBothUsageWindows() async throws {
        let home = try fixtureHome("normal")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient()
        let catalog = home.appendingPathComponent("switcher-quota-model-catalog.json")
        let identity = try await client.readIdentity(profileHome: home)
        #expect(identity.accountID == "fixture")
        #expect(!FileManager.default.fileExists(atPath: catalog.path))
        let usage = try await client.readWeeklyUsage(profileHome: home)
        let document = try JSONSerialization.jsonObject(with: Data(contentsOf: catalog)) as? [String: Any]
        let models = try #require(document?["models"] as? [[String: Any]])
        #expect(models.count == 1)
        let model = try #require(models.first)
        #expect(model["slug"] as? String == "switcher-quota-only")
        #expect(model["display_name"] as? String == "Quota only")
        #expect(model["base_instructions"] as? String == "")
        #expect((model["supported_reasoning_levels"] as? [Any])?.isEmpty == true)
        #expect(model["shell_type"] as? String == "disabled")
        #expect(model["visibility"] as? String == "hide")
        #expect(model["supported_in_api"] as? Bool == false)
        #expect(model["priority"] as? Int == 0)
        #expect(model["supports_reasoning_summaries"] as? Bool == false)
        #expect(model["support_verbosity"] as? Bool == false)
        #expect(model["supports_parallel_tool_calls"] as? Bool == false)
        #expect((model["experimental_supported_tools"] as? [Any])?.isEmpty == true)
        let truncation = try #require(model["truncation_policy"] as? [String: Any])
        #expect(truncation["mode"] as? String == "tokens")
        #expect(truncation["limit"] as? Int == 1)
        #expect(usage.remainingPercent == 42)
        #expect(usage.fiveHourRemainingPercent == 67)
        #expect(usage.resetCreditsRemaining == 2)
        try await client.stopUsageSessions()
    }

    @Test func quotaSessionFallsBackWithoutModelCatalogWhenCLIRejectsCatalog() async throws {
        let home = try fixtureHome("reject-model-catalog")
        let sibling = try fixtureHome("reject-model-catalog")
        defer { try? FileManager.default.removeItem(at: home); try? FileManager.default.removeItem(at: sibling) }
        let client = makeClient()
        let usage = try await client.readWeeklyUsage(profileHome: home)
        #expect(usage.remainingPercent == 42)
        #expect(try launchCount(home) == 2)
        // Sibling profile shares the executable-level fallback without repeating a rejected launch.
        let siblingUsage = try await client.readWeeklyUsage(profileHome: sibling)
        #expect(siblingUsage.remainingPercent == 42)
        #expect(try launchCount(sibling) == 1)
        try await client.stopUsageSessions()
        let second = try await client.readWeeklyUsage(profileHome: home)
        #expect(second.remainingPercent == 42)
        #expect(try launchCount(home) == 3)
        #expect(!FileManager.default.fileExists(atPath: home.appendingPathComponent("overlap").path))
        try await client.stopUsageSessions()
    }

    @Test func quotaSessionSurfacesUnrelatedStartupFailureWithoutFallback() async throws {
        let home = try fixtureHome("fail-startup")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient()
        do {
            _ = try await client.readWeeklyUsage(profileHome: home)
            Issue.record("Expected startup failure")
        } catch {
            #expect(
                error as? CodexClientError
                    == .connectionClosedWithDetails("Error: unrelated startup failure while logging model_catalog_json options")
            )
        }
        #expect(try launchCount(home) == 1)
        try await client.stopUsageSessions()
    }

    @Test func loginAcceptsCompletionBeforeStartResponse() async throws {
        let home = try fixtureHome("login")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient()
        let identity = try await client.login(profileHome: home)
        #expect(identity.email == "fixture@example.test")
    }

    @Test func failedCompletionRecoversOnlyNewIndependentlyVerifiedCredential() async throws {
        let home = try fixtureHome("login-failed-saved")
        defer { try? FileManager.default.removeItem(at: home) }
        let identity = try await makeClient().login(profileHome: home)
        #expect(identity.accountID == "fixture")
        #expect(identity.email == "fixture@example.test")
        #expect(try launchCount(home) == 2)
    }

    @Test(arguments: ["login-failed-empty", "login-failed-mismatch", "login-failed-existing"])
    func failedCompletionNeverAcceptsMissingMismatchedOrExistingCredential(_ mode: String) async throws {
        let home = try fixtureHome(mode)
        defer { try? FileManager.default.removeItem(at: home) }
        if mode == "login-failed-existing" {
            try TestAuthFixture.authJSON(accountID: "fixture", email: "fixture@example.test", accessToken: "fixture-only")
                .write(to: home.appending(path: "auth.json"))
        }
        do { _ = try await makeClient().login(profileHome: home); Issue.record("Unverified login must fail") }
        catch let error as CodexClientError {
            if mode == "login-failed-mismatch" { #expect(error == .identityUnavailable) }
            else { #expect(error == .loginFailed("account reload failed")) }
        }
    }

    @Test func aSilentServerTimesOut() async throws {
        let home = try fixtureHome("timeout")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient(timeout: .milliseconds(300))
        do {
            _ = try await client.readIdentity(profileHome: home)
            Issue.record("Expected a timeout")
        } catch { #expect(error as? CodexClientError == .timeout) }
    }

    @Test func pendingLoginCanBeCancelled() async throws {
        let home = try fixtureHome("cancel")
        defer { try? FileManager.default.removeItem(at: home) }
        let signal = BrowserSignal()
        let client = CodexClient(locator: .init(explicitURL: URL(fileURLWithPath: fixtureExecutable!)),
            openBrowser: { _ in await signal.opened() })
        let task = Task { try await client.login(profileHome: home) }
        for _ in 0..<1000 {
            if await signal.isOpen { break }
            try await Task.sleep(for: .milliseconds(5))
        }
        #expect(await signal.isOpen)
        task.cancel()
        do { _ = try await task.value; Issue.record("Expected cancellation") }
        catch { #expect(error is CancellationError) }
    }

    @Test func repeatedAndConcurrentQuotaReadsReuseOneProcessPerProfile() async throws {
        let home = try fixtureHome("normal")
        let other = try fixtureHome("normal")
        defer { try? FileManager.default.removeItem(at: home); try? FileManager.default.removeItem(at: other) }
        let client = makeClient()
        _ = try await client.readWeeklyUsage(profileHome: home)
        try await withThrowingTaskGroup(of: Int.self) { group in
            for _ in 0..<6 {
                group.addTask { try await client.readWeeklyUsage(profileHome: home).remainingPercent }
            }
            for try await remaining in group { #expect(remaining == 42) }
        }
        _ = try await client.readWeeklyUsage(profileHome: other)
        #expect(try launchCount(home) == 1)
        #expect(try launchCount(other) == 1)
        let requests = try String(contentsOf: home.appendingPathComponent("requests"), encoding: .utf8)
        #expect(requests.components(separatedBy: "initialize\n").count - 1 == 1)
        #expect(requests.components(separatedBy: "account/rateLimits/read").count - 1 == 7)
        try await client.stopUsageSessions()
    }

    @Test func credentialReplacementAndExplicitStopReopenQuotaSession() async throws {
        let home = try fixtureHome("normal")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient()
        try Data("first".utf8).write(to: home.appendingPathComponent("auth.json"))
        _ = try await client.readWeeklyUsage(profileHome: home)
        try Data("replacement".utf8).write(to: home.appendingPathComponent("auth.json"))
        _ = try await client.readWeeklyUsage(profileHome: home)
        #expect(try launchCount(home) == 2)
        try await client.stopUsageSessions()
        _ = try await client.readWeeklyUsage(profileHome: home)
        #expect(try launchCount(home) == 3)
        try await client.stopUsageSessions()
    }

    @Test func failedQuotaProcessIsDiscardedAndNextReadRecovers() async throws {
        let home = try fixtureHome("exit-once")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient()
        await #expect(throws: (any Error).self) { try await client.readWeeklyUsage(profileHome: home) }
        #expect(try await client.readWeeklyUsage(profileHome: home).remainingPercent == 42)
        #expect(try launchCount(home) == 2)
        try await client.stopUsageSessions()
    }

    @Test func cancelledQuotaReadStopsTheProcessAndRecovers() async throws {
        let home = try fixtureHome("quota-timeout")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient()
        let read = Task { try await client.readWeeklyUsage(profileHome: home) }
        for _ in 0..<1000 {
            let log = (try? String(contentsOf: home.appendingPathComponent("requests"), encoding: .utf8)) ?? ""
            if log.contains("account/rateLimits/read") { break }
            try await Task.sleep(for: .milliseconds(5))
        }
        read.cancel()
        await #expect(throws: CancellationError.self) { try await read.value }
        try Data("normal".utf8).write(to: home.appendingPathComponent("fixture-mode"))
        #expect(try await client.readWeeklyUsage(profileHome: home).remainingPercent == 42)
        #expect(try launchCount(home) == 2)
        try await client.stopUsageSessions()
    }

    @Test(arguments: ["hold-initialize", "hold-quota"])
    func credentialReplacementDuringAnRPCIsDetected(_ mode: String) async throws {
        let home = try fixtureHome(mode)
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient()
        try Data("old".utf8).write(to: home.appendingPathComponent("auth.json"))
        let read = Task { try await client.readWeeklyUsage(profileHome: home) }
        try await waitForRequest(mode == "hold-initialize" ? "initialize" : "account/rateLimits/read", home: home)
        try Data("replacement".utf8).write(to: home.appendingPathComponent("auth.json"))
        try Data().write(to: home.appendingPathComponent("release"))
        _ = try await read.value
        try Data("normal".utf8).write(to: home.appendingPathComponent("fixture-mode"))
        _ = try await client.readWeeklyUsage(profileHome: home)
        #expect(try launchCount(home) == 2)
        #expect(!FileManager.default.fileExists(atPath: home.appendingPathComponent("overlap").path))
        try await client.stopUsageSessions()
    }

    @Test func profileOperationsPreserveSiblingSessionsAndEvictRemovedProfiles() async throws {
        let home = try fixtureHome("normal")
        let sibling = try fixtureHome("normal")
        defer { try? FileManager.default.removeItem(at: home); try? FileManager.default.removeItem(at: sibling) }
        let client = makeClient()
        _ = try await client.readWeeklyUsage(profileHome: home)
        _ = try await client.readWeeklyUsage(profileHome: sibling)
        #expect(try await client.consumeResetCredit(profileHome: home, creditID: "test", idempotencyKey: "test") == .reset)
        _ = try await client.readWeeklyUsage(profileHome: sibling)
        #expect(try launchCount(sibling) == 1)
        #expect(await client.usageSessionCount == 2)
        try await client.forgetUsageSession(profileHome: home)
        #expect(await client.usageSessionCount == 1)
        _ = try await client.readWeeklyUsage(profileHome: home)
        #expect(await client.usageSessionCount == 2)
        #expect(!FileManager.default.fileExists(atPath: home.appendingPathComponent("overlap").path))
        try await client.stopUsageSessions()
    }

    private func waitForRequest(_ method: String, home: URL) async throws {
        for _ in 0..<1000 {
            let requests = (try? String(contentsOf: home.appendingPathComponent("requests"), encoding: .utf8)) ?? ""
            if requests.split(separator: "\n").contains(Substring(method)) { return }
            try await Task.sleep(for: .milliseconds(5))
        }
        throw CodexClientError.timeout
    }

    @Test func timedOutQuotaSessionIsDiscarded() async throws {
        let home = try fixtureHome("quota-timeout\r\n")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = makeClient(timeout: .seconds(2))
        do { _ = try await client.readWeeklyUsage(profileHome: home); Issue.record("Expected timeout") }
        catch { #expect(error as? CodexClientError == .timeout) }
        try Data("normal".utf8).write(to: home.appendingPathComponent("fixture-mode"))
        #expect(try await client.readWeeklyUsage(profileHome: home).remainingPercent == 42)
        #expect(try launchCount(home) == 2)
        try await client.stopUsageSessions()
    }

    @Test func unusedQuotaSessionsExpire() async throws {
        let home = try fixtureHome("normal")
        defer { try? FileManager.default.removeItem(at: home) }
        let client = CodexClient(locator: .init(explicitURL: URL(fileURLWithPath: fixtureExecutable!)),
                                 usageSessionIdleTimeout: .milliseconds(40))
        _ = try await client.readWeeklyUsage(profileHome: home)
        try await Task.sleep(for: .milliseconds(120))
        _ = try await client.readWeeklyUsage(profileHome: home)
        #expect(try launchCount(home) == 2)
        try await client.stopUsageSessions()
    }

    @Test func parsesCodexBucketCreditsEmailFallbackFramingErrorsAndParsers() async throws {
        let client = makeClient()

        let bucketHome = try fixtureHome("usage-codex-bucket")
        defer { try? FileManager.default.removeItem(at: bucketHome) }
        let bucketUsage = try await client.readWeeklyUsage(profileHome: bucketHome)
        #expect(bucketUsage.remainingPercent == 60)
        #expect(bucketUsage.fiveHourRemainingPercent == 75)
        #expect(bucketUsage.resetCreditsRemaining == nil)
        #expect(bucketUsage.resetCredits?.count == 2)
        #expect(bucketUsage.resetCredits?.first?.id == "c1")
        #expect(bucketUsage.resetCredits?.first?.expiresAt == Date(timeIntervalSince1970: 1_999_999_000))
        #expect(bucketUsage.resetCredits?.last?.expiresAt == nil)
        try await client.stopUsageSessions()

        let fallbackHome = try fixtureHome("identity-email-only")
        defer { try? FileManager.default.removeItem(at: fallbackHome) }
        try TestAuthFixture.authJSON(accountID: "local-ws", email: "fallback@example.test")
            .write(to: fallbackHome.appendingPathComponent("auth.json"))
        let fallbackIdentity = try await client.readIdentity(profileHome: fallbackHome)
        #expect(fallbackIdentity == AccountIdentity(accountID: "local-ws", email: "fallback@example.test"))

        let framingHome = try fixtureHome("other-error-and-eof-line")
        defer { try? FileManager.default.removeItem(at: framingHome) }
        let framed = try await client.readIdentity(profileHome: framingHome)
        #expect(framed.accountID == "fixture")

        let malformedHome = try fixtureHome("malformed-json")
        defer { try? FileManager.default.removeItem(at: malformedHome) }
        await #expect(throws: CodexClientError.malformedResponse) {
            try await client.readIdentity(profileHome: malformedHome)
        }


        let consumeErrHome = try fixtureHome("consume-error")
        defer { try? FileManager.default.removeItem(at: consumeErrHome) }
        await #expect(throws: CodexClientError.remoteError(code: 409, message: "credit already consumed")) {
            try await client.consumeResetCredit(profileHome: consumeErrHome, creditID: "c1", idempotencyKey: "k1")
        }
        #expect(try launchCount(consumeErrHome) == 1)

        // Verify outgoing creditId & idempotencyKey serialization and all four consume outcomes.
        let consumeCases: [(String, ResetCreditOutcome)] = [
            ("consume-reset", .reset),
            ("consume-nothing", .nothingToReset),
            ("consume-no-credit", .noCredit),
            ("consume-redeemed", .alreadyRedeemed),
        ]
        for (mode, expectedOutcome) in consumeCases {
            try Data(mode.utf8).write(to: consumeErrHome.appendingPathComponent("fixture-mode"))
            let outcome = try await client.consumeResetCredit(
                profileHome: consumeErrHome,
                creditID: "c-verify",
                idempotencyKey: "k-verify"
            )
            #expect(outcome == expectedOutcome)
        }

        // Direct checks for FastJSONParser and ISO8601Timestamp edge cases.
        let parsedVal = try FastJSONParser.parseObject(from: Data(#"{"i":42,"d":300.5,"huge":1e100,"s":"a\uD83D\uDE00b"}"#.utf8)) {
            try $0.value(depth: 0)
        }
        #expect(parsedVal["s"]?.stringValue == "a😀b")
        #expect(parsedVal["i"]?.intValue == 42)
        #expect(parsedVal["d"]?.intValue == nil && parsedVal["d"]?.doubleValue == 300.5)
        #expect(parsedVal["huge"]?.intValue == nil)
        #expect(throws: CodexClientError.malformedResponse) {
            try FastJSONParser.parseObject(from: Data(#"{"a":1} trailing"#.utf8)) { try $0.value(depth: 0) }
        }
        let deep = String(repeating: "{\"a\":", count: 70) + "1" + String(repeating: "}", count: 70)
        #expect(throws: CodexClientError.malformedResponse) {
            try FastJSONParser.parseObject(from: Data(deep.utf8)) { try $0.value(depth: 0) }
        }

        let ts = try #require(ISO8601Timestamp.parse("2026-02-28T23:59:59.500Z"))
        #expect(ISO8601Timestamp.format(Date(timeIntervalSince1970: 1_750_000_000)) == "2025-06-15T15:06:40Z")
        #expect(ISO8601Timestamp.format(Date(timeIntervalSince1970: 1e20)) == nil)
        let isoEncoder = JSONEncoder()
        isoEncoder.dateEncodingStrategy = ISO8601Timestamp.encodeDateStrategy
        #expect(throws: EncodingError.self) {
            try isoEncoder.encode([Date(timeIntervalSince1970: 1e20)])
        }
        #expect(ISO8601Timestamp.parse("2026-02-29T00:00:00Z") == nil)
        #expect(ISO8601Timestamp.parse("2024-02-29T00:00:00+02:30") != nil)
        #expect(ISO8601Timestamp.parse("2026-12-01T10:00:00+0000") == ISO8601Timestamp.parse("2026-12-01T10:00:00Z"))
        #expect(ts.timeIntervalSince1970 > 1_700_000_000)
    }

    @Test func parsesCodex0177WeeklyOnlyQuotaWorkspaceRoutingAndRejectsAccountMismatches() async throws {
        let client = makeClient()

        let weeklyHome = try fixtureHome("usage-weekly-only-0177")
        defer { try? FileManager.default.removeItem(at: weeklyHome) }
        try TestAuthFixture.authJSON(accountID: "ws-pro-0177", email: "pro@example.test")
            .write(to: weeklyHome.appendingPathComponent("auth.json"))
        let weeklyUsage = try await client.readWeeklyUsage(profileHome: weeklyHome, expectedAccountID: "ws-pro-0177")
        #expect(weeklyUsage.remainingPercent == 99)
        #expect(weeklyUsage.resetsAt == Date(timeIntervalSince1970: 2_000_000_300))
        #expect(weeklyUsage.fiveHourRemainingPercent == nil)
        #expect(weeklyUsage.fiveHourResetsAt == nil)
        #expect(weeklyUsage.resetCreditsRemaining == 2)
        #expect(weeklyUsage.resetCredits?.count == 1)
        #expect(weeklyUsage.resetCredits?.first?.id == "c-0177")
        #expect(weeklyUsage.resetCredits?.first?.expiresAt == Date(timeIntervalSince1970: 1_999_999_000))

        await #expect(throws: CodexClientError.identityUnavailable) {
            try await client.readWeeklyUsage(profileHome: weeklyHome, expectedAccountID: "ws-different")
        }

        try TestAuthFixture.authJSON(accountID: "ws-local-other", email: "pro@example.test")
            .write(to: weeklyHome.appendingPathComponent("auth.json"))
        await #expect(throws: CodexClientError.identityUnavailable) {
            try await client.readWeeklyUsage(profileHome: weeklyHome)
        }
        try await client.stopUsageSessions()

        let routedHome = try fixtureHome("identity-workspace-routing")
        defer { try? FileManager.default.removeItem(at: routedHome) }
        let routedIdentity = try await client.readIdentity(profileHome: routedHome)
        #expect(routedIdentity == AccountIdentity(accountID: "ws-routed", email: "pro@example.test"))

        try TestAuthFixture.authJSON(accountID: "ws-routed", email: "pro@example.test")
            .write(to: routedHome.appendingPathComponent("auth.json"))
        #expect(try await client.readIdentity(profileHome: routedHome) == routedIdentity)

        try TestAuthFixture.authJSON(accountID: "ws-conflict", email: "pro@example.test")
            .write(to: routedHome.appendingPathComponent("auth.json"))
        await #expect(throws: CodexClientError.identityUnavailable) {
            try await client.readIdentity(profileHome: routedHome)
        }

        // Legacy quota response without top-level accountId still rejects expected-vs-local credential mismatch.
        let legacyMismatchHome = try fixtureHome("normal")
        defer { try? FileManager.default.removeItem(at: legacyMismatchHome) }
        try TestAuthFixture.authJSON(accountID: "ws-local-b", email: "b@example.test")
            .write(to: legacyMismatchHome.appendingPathComponent("auth.json"))
        await #expect(throws: CodexClientError.identityUnavailable) {
            try await client.readWeeklyUsage(profileHome: legacyMismatchHome, expectedAccountID: "ws-expected-a")
        }
        try await client.stopUsageSessions()

        // Conflicting legacy accountId and workspaceRouting.chatgptAccountId inside one RPC response must fail.
        let rpcConflictHome = try fixtureHome("identity-routing-conflict")
        defer { try? FileManager.default.removeItem(at: rpcConflictHome) }
        await #expect(throws: CodexClientError.identityUnavailable) {
            try await client.readIdentity(profileHome: rpcConflictHome)
        }
    }

    @Test func isSafeSignInURLAndDefaultOpenBrowserRejectUnsafeSignInURLs() async throws {
        #expect(CodexClient.isSafeSignInURL(try #require(URL(string: "https://auth.openai.com/login"))))
        #expect(CodexClient.isSafeSignInURL(try #require(URL(string: "HTTPS://auth.openai.com/login"))))
        #expect(CodexClient.isSafeSignInURL(try #require(URL(string: "http://localhost:1455/callback"))))
        #expect(CodexClient.isSafeSignInURL(try #require(URL(string: "http://LOCALHOST:1455/callback"))))
        #expect(CodexClient.isSafeSignInURL(try #require(URL(string: "http://127.0.0.1:1455/callback"))))
        #expect(CodexClient.isSafeSignInURL(try #require(URL(string: "http://[::1]:1455/callback"))))

        #expect(!CodexClient.isSafeSignInURL(try #require(URL(string: "https://"))))
        #expect(!CodexClient.isSafeSignInURL(try #require(URL(string: "https:///path"))))
        #expect(!CodexClient.isSafeSignInURL(try #require(URL(string: "http://example.com/login"))))
        #expect(!CodexClient.isSafeSignInURL(try #require(URL(string: "http://localhost@evil.com/"))))
        #expect(!CodexClient.isSafeSignInURL(try #require(URL(string: "file:///etc/passwd"))))
        #expect(!CodexClient.isSafeSignInURL(try #require(URL(string: "javascript:alert(1)"))))

        await #expect(throws: CodexClientError.loginFailed("不支持此登录地址。")) {
            try await CodexClient.defaultOpenBrowser(try #require(URL(string: "http://example.com/login")))
        }
        await #expect(throws: CodexClientError.loginFailed("不支持此登录地址。")) {
            try await CodexClient.defaultOpenBrowser(try #require(URL(string: "https://")))
        }
    }

    @Test func profileEnvironmentStripsOverridesAndIsolatesProfileRPCsWhileLoginKeepsThem() async throws {
        let stripped = CodexClient.profileEnvironment([
            "PATH": "/usr/bin",
            "SWITCHER_KEEP": "keep",
            "CODEX_API_KEY": "k1",
            "codex_access_token": "k2",
            "OpenAI_Api_Key": "k3",
            "OPENAI_BASE_URL": "https://override.example.test",
            "OPENAI_FEDERATION_RULE_ID": "rule",
            "OPENAI_IDENTITY_TOKEN_FILE": "/tmp/token",
            "CODEX_SQLITE_HOME": "/tmp/sqlite",
            "CODEX_REFRESH_TOKEN_URL_OVERRIDE": "https://refresh.example.test",
            "CODEX_REVOKE_TOKEN_URL_OVERRIDE": "https://revoke.example.test",
        ])
        #expect(stripped == ["PATH": "/usr/bin", "SWITCHER_KEEP": "keep"])

        let overrideNames = [
            "CODEX_API_KEY",
            "CODEX_ACCESS_TOKEN",
            "OPENAI_API_KEY",
            "OPENAI_BASE_URL",
            "OPENAI_FEDERATION_RULE_ID",
            "OPENAI_IDENTITY_TOKEN_FILE",
            "CODEX_SQLITE_HOME",
            "CODEX_REFRESH_TOKEN_URL_OVERRIDE",
            "CODEX_REVOKE_TOKEN_URL_OVERRIDE",
        ]
        var env = ProcessInfo.processInfo.environment
        for name in overrideNames { env[name] = "override-\(name)" }

        let home = try fixtureHome("normal")
        let loginHome = try fixtureHome("login")
        defer { try? FileManager.default.removeItem(at: home); try? FileManager.default.removeItem(at: loginHome) }

        let client = CodexClient(
            locator: .init(explicitURL: URL(fileURLWithPath: fixtureExecutable!)),
            requestTimeout: .seconds(5),
            environment: env,
            openBrowser: { _ in }
        )

        _ = try await client.readIdentity(profileHome: home)
        _ = try await client.readWeeklyUsage(profileHome: home)
        _ = try await client.refreshIdentity(profileHome: home)
        _ = try await client.consumeResetCredit(profileHome: home, creditID: "c", idempotencyKey: "k")
        #expect(!FileManager.default.fileExists(atPath: home.appendingPathComponent("env-overrides").path))

        _ = try await client.login(profileHome: loginHome)
        let logged = try String(contentsOf: loginHome.appendingPathComponent("env-overrides"), encoding: .utf8)
            .split(whereSeparator: \.isNewline)
            .map(String.init)
        #expect(Set(logged) == Set(overrideNames))
        try await client.stopUsageSessions()
    }

    private func launchCount(_ home: URL) throws -> Int {
        try String(contentsOf: home.appendingPathComponent("launches"), encoding: .utf8).split(separator: "\n").count
    }

    private func makeClient(timeout: Duration = .seconds(5)) -> CodexClient {
        CodexClient(locator: .init(explicitURL: URL(fileURLWithPath: fixtureExecutable!)), requestTimeout: timeout,
            openBrowser: { url in #expect(url.host == "example.test") })
    }
    private func fixtureHome(_ scenario: String) throws -> URL {
        let home = FileManager.default.temporaryDirectory.appendingPathComponent("switcher-rpc-test-\(UUID())")
        try FileManager.default.createDirectory(at: home, withIntermediateDirectories: true)
        try Data(scenario.utf8).write(to: home.appendingPathComponent("fixture-mode"))
        return home
    }
}

private actor BrowserSignal {
    var isOpen = false
    func opened() { isOpen = true }
}
