import Foundation
import Testing
@testable import SwitcherCore

struct OrganizationTests {
    @Test func legacyRegistryDecodesWithTenStableBuiltIns() throws {
        let data = Data(#"{"accounts":[]}"#.utf8)
        let registry = try JSONDecoder().decode(AccountRegistry.self, from: data)
        #expect(registry.tags.count == 10)
        #expect(Set(registry.tags.map(\.id)).count == 10)
        #expect(registry.groups.isEmpty)
        let again = try JSONDecoder().decode(AccountRegistry.self, from: JSONEncoder().encode(registry))
        #expect(again == registry)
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
            _ = try await store.organize(OrganizationChange(action: "create", kind: "tag", name: " PLUS "))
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
