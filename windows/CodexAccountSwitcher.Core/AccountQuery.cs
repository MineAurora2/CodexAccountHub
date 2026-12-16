namespace CodexAccountSwitcher.Core;

public enum AccountSort { Manual, Name, Recent, Remaining }
public sealed class AccountQueryOptions
{
    public string Search { get; set; } = "";
    public Guid? GroupID { get; set; }
    public bool Ungrouped { get; set; }
    public HashSet<Guid> TagIDs { get; } = [];
    public bool Untagged { get; set; }
    public bool MatchAll { get; set; }
    public AccountSort Sort { get; set; }
    public bool HasFilter => !string.IsNullOrWhiteSpace(Search) || GroupID != null || Ungrouped || Untagged || TagIDs.Count > 0;
}
public static class AccountQuery
{
    public static IEnumerable<AccountRow> Apply(AccountSnapshot state, AccountQueryOptions query)
    {
        var tags = state.Tags ?? [];
        var groups = state.Groups ?? [];
        var search = query.Search.Trim();
        var rows = state.Accounts.Where(row => {
            var p = row.Profile;
            var ids = p.TagIDs ?? [];
            if (query.Ungrouped && p.GroupID != null || query.GroupID != null && p.GroupID != query.GroupID) return false;
            if (query.Untagged && ids.Length != 0) return false;
            if (query.TagIDs.Count > 0 && !(query.MatchAll ? query.TagIDs.All(ids.Contains) : query.TagIDs.Any(ids.Contains))) return false;
            return search.Length == 0 || new[] { p.DisplayName, p.Email, p.Note,
                string.Join(" ", tags.Where(t => ids.Contains(t.Id)).Select(t => t.Name)),
                groups.FirstOrDefault(g => g.Id == p.GroupID)?.Name }.Any(value => value?.Contains(search, StringComparison.OrdinalIgnoreCase) == true);
        });
        return query.Sort switch {
            AccountSort.Name => rows.OrderBy(r => r.DisplayTitle, StringComparer.CurrentCultureIgnoreCase),
            AccountSort.Recent => rows.OrderByDescending(r => r.Profile.LastUsedAt),
            AccountSort.Remaining => rows.OrderByDescending(r => r.Usage?.RemainingPercent),
            _ => rows
        };
    }
}
