using CodexAccountSwitcher.Core;
namespace CodexAccountSwitcher.Checks;
internal static class OrganizationChecks
{
    public static void Run()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var group = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var rows = new AccountRow[] {
            new(new(Guid.NewGuid(), "Alpha", "alpha@example.test", "Work", [a, b], group, now), "A", new(20, now, null, null), null),
            new(new(Guid.NewGuid(), "Beta", "beta@example.test", TagIDs: [b]), "B", new(90, now, null, null), null),
            new(new(Guid.NewGuid(), "Gamma", "gamma@example.test"), "G", null, null)
        };
        var state = AccountSnapshot.Empty with { Accounts = rows, Tags = [new(a, "First"), new(b, "Second")], Groups = [new(group, "Studio")] };
        var q = new AccountQueryOptions();
        void Expect(params int[] indices) => CheckSupport.Require(AccountQuery.Apply(state, q).Select(r => r.Profile.Id).SequenceEqual(indices.Select(i => rows[i].Profile.Id)), "Account query result mismatch.");
        Expect(0, 1, 2);
        q.Search = " STUDIO "; Expect(0);
        q.Search = "FIRST"; Expect(0);
        q.Search = "work"; Expect(0);
        q.Search = "BETA@"; Expect(1);
        q.Search = ""; q.TagIDs.UnionWith([a, b]); Expect(0, 1);
        q.MatchAll = true; Expect(0);
        q.GroupID = Guid.NewGuid(); Expect();
        q.GroupID = null; q.TagIDs.Clear(); q.Ungrouped = true; Expect(1, 2);
        q.Ungrouped = false; q.Untagged = true; Expect(2);
        q.Untagged = false; q.Sort = AccountSort.Remaining; Expect(1, 0, 2);
        q.Sort = AccountSort.Recent; Expect(0, 1, 2);
        q.Sort = AccountSort.Name; Expect(1, 2, 0); // Display title uses note when present.
        CheckSupport.Require(state.Accounts.SequenceEqual(rows), "Sorting must not mutate the original account order.");
    }
}
