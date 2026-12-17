import Foundation
import Testing
@testable import SwitcherCore

struct OrganizationTests {
    @Test func legacyRegistryDecodesWithFourStableBuiltIns() throws {
        let data = Data(#"{"accounts":[]}"#.utf8)
        let registry = try JSONDecoder().decode(AccountRegistry.self, from: data)
        #expect(registry.tags.map(\.name) == ["降智", "满血", "日抛", "试用"])
        #expect(registry.tags.map(\.id.uuidString) == [
            "00000000-0000-4000-8000-000000000001",
            "00000000-0000-4000-8000-000000000002",
            "00000000-0000-4000-8000-000000000007",
            "00000000-0000-4000-8000-000000000008"
        ])
        #expect(Set(registry.tags.map(\.id)).count == 4)
        #expect(registry.tags.allSatisfy { $0.builtIn })
        #expect(registry.groups.isEmpty)
        let again = try JSONDecoder().decode(AccountRegistry.self, from: JSONEncoder().encode(registry))
        #expect(again == registry)
    }

    @Test(arguments: [false, true])
    func retiredBuiltInsAndAccountLinksAreRemovedPersistently(missingTagRecords: Bool) async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        try FileManager.default.createDirectory(at: root, withIntermediateDirectories: true)
        let legacyNames = ["降智", "满血", "plus", "pro-10x", "pro-20x", "pro-50x", "日抛", "试用", "Business-标准", "Business-高阶"]
        let legacyTags = legacyNames.enumerated().map { index, name in
            AccountCategory(id: UUID(uuidString: String(format: "00000000-0000-4000-8000-%012d", index + 1))!, name: name, builtIn: true)
        }
        let retiredTags = [2, 3, 4, 5, 8, 9].map { legacyTags[$0] }
        let customTags = retiredTags.map { AccountCategory(name: $0.name) }
        let retainedIDs = [0, 1, 6, 7].map { legacyTags[$0].id }
        let group = AccountCategory(name: "工作组")
        var mixed = AccountProfile(id: UUID(), displayName: "Mixed", email: "mixed@example.test", accountID: "mixed",
                                   createdAt: Date(timeIntervalSince1970: 1_700_000_000), note: "保留备注")
        mixed.tagIDs = legacyTags.map(\.id) + customTags.map(\.id)
        mixed.groupID = group.id
        mixed.lastUsedAt = Date(timeIntervalSince1970: 1_700_000_100)
        var retiredOnly = AccountProfile(id: UUID(), displayName: "Retired", email: nil, accountID: "retired", createdAt: mixed.createdAt)
        retiredOnly.tagIDs = retiredTags.map(\.id)
        let untagged = AccountProfile(id: UUID(), displayName: "Untagged", email: nil, accountID: "untagged", createdAt: mixed.createdAt)
        let legacy = AccountRegistry(activeAccountID: mixed.id, accounts: [mixed, retiredOnly, untagged],
                                     tags: (missingTagRecords ? AccountCategory.builtInTags : legacyTags) + customTags, groups: [group])
        let accountsURL = root.appendingPathComponent("accounts.json")
        let encoder = JSONEncoder()
        encoder.dateEncodingStrategy = ISO8601Timestamp.encodeDateStrategy
        try encoder.encode(legacy).write(to: accountsURL)

        let store = AccountStore(baseURL: root, activeHomeURL: root.appendingPathComponent("active"))
        let migrated = try await store.loadRegistry()
        var expectedMixed = mixed
        expectedMixed.tagIDs = retainedIDs + customTags.map(\.id)
        var expectedRetiredOnly = retiredOnly
        expectedRetiredOnly.tagIDs = []
        let expected = AccountRegistry(activeAccountID: mixed.id, accounts: [expectedMixed, expectedRetiredOnly, untagged],
                                       tags: AccountCategory.builtInTags + customTags, groups: [group])
        #expect(migrated == expected)
        #expect(try await store.loadRegistry() == expected)
        let savedBytes = try Data(contentsOf: accountsURL)
        let decoder = JSONDecoder()
        decoder.dateDecodingStrategy = ISO8601Timestamp.decodeDateStrategy
        #expect(try decoder.decode(AccountRegistry.self, from: savedBytes) == expected)

        let timestamp = Date(timeIntervalSince1970: 1_000_000_000)
        try FileManager.default.setAttributes([.modificationDate: timestamp], ofItemAtPath: accountsURL.path)
        let reopened = AccountStore(baseURL: root, activeHomeURL: root.appendingPathComponent("active"))
        #expect(try await reopened.loadRegistry() == expected)
        #expect(try Data(contentsOf: accountsURL) == savedBytes)
        #expect(try FileManager.default.attributesOfItem(atPath: accountsURL.path)[.modificationDate] as? Date == timestamp)
    }

    @Test func retiredNamesCanBeCreatedAsCustomTags() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let store = AccountStore(baseURL: root, activeHomeURL: root.appendingPathComponent("active"))
        for name in ["plus", "pro-10x", "pro-20x", "pro-50x", "Business-标准", "Business-高阶"] {
            let registry = try await store.organize(OrganizationChange(action: "create", kind: "tag", name: name))
            let tag = try #require(registry.tags.last)
            #expect(tag.name == name && !tag.builtIn)
        }
        let reopened = AccountStore(baseURL: root, activeHomeURL: root.appendingPathComponent("active"))
        #expect(try await reopened.loadRegistry().tags.count == 10)
    }
    @Test func categoryAndBatchChangesArePersistentAndAtomic() async throws {
        let root = FileManager.default.temporaryDirectory.appendingPathComponent(UUID().uuidString)
        defer { try? FileManager.default.removeItem(at: root) }
        let store = AccountStore(baseURL: root, activeHomeURL: root.appendingPathComponent("active"))
        let ids = [UUID(), UUID()]
        for id in ids {
            let home = try await store.createProfileDirectory(id: id)
            try Data("fixture".utf8).write(to: home.appendingPathComponent("auth.json"))
            try await store.addProfile(AccountProfile(id: id, displayName: "Fixture", email: nil, accountID: id.uuidString, createdAt: Date(timeIntervalSince1970: 1_700_000_000)))
        }
        var registry = try await store.organize(OrganizationChange(action: "create", kind: "group", name: " Work "))
        let group = try #require(registry.groups.first)
        #expect(group.name == "Work")
        registry = try await store.organize(OrganizationChange(action: "create", kind: "tag", name: "Custom"))
        let custom = try #require(registry.tags.last)
        let builtIn = registry.tags[0]
        registry = try await store.organize(OrganizationChange(action: "addTags", accountIDs: ids, tagIDs: [builtIn.id, custom.id]))
        registry = try await store.organize(OrganizationChange(action: "setGroup", accountIDs: ids, groupID: group.id))
        let before = registry
        do {
            _ = try await store.organize(OrganizationChange(action: "removeTags", accountIDs: [ids[0], UUID()], tagIDs: [custom.id]))
            Issue.record("Invalid batch must fail")
        } catch {}
        #expect(try await store.loadRegistry() == before)
        do {
            _ = try await store.organize(OrganizationChange(action: "rename", kind: "tag", categoryID: builtIn.id, name: "Other"))
            Issue.record("Built-in tag must be protected")
        } catch {}
        do {
            _ = try await store.organize(OrganizationChange(action: "create", kind: "tag", name: " 满血 "))
            Issue.record("Duplicate name must fail")
        } catch {}
        registry = try await store.organize(OrganizationChange(action: "rename", kind: "group", categoryID: group.id, name: "Renamed"))
        #expect(registry.accounts.allSatisfy { $0.groupID == group.id })
        registry = try await store.organize(OrganizationChange(action: "removeTags", accountIDs: [ids[0]], tagIDs: [custom.id]))
        #expect(registry.accounts[0].tagIDs == [builtIn.id])
        registry = try await store.organize(OrganizationChange(action: "delete", kind: "tag", categoryID: custom.id))
        registry = try await store.organize(OrganizationChange(action: "delete", kind: "group", categoryID: group.id))
        #expect(registry.accounts.count == 2)
        #expect(registry.accounts.allSatisfy { $0.groupID == nil && $0.tagIDs == [builtIn.id] })
        let reopened = AccountStore(baseURL: root, activeHomeURL: root.appendingPathComponent("active"))
        #expect(try await reopened.loadRegistry() == registry)
    }
}
