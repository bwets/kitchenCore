namespace KitchenCore.Shared;

/// <summary>Lifecycle of a menu entry.</summary>
public enum EntryStatus
{
    /// <summary>Decided. The default.</summary>
    Planned,

    /// <summary>Asked for by a requestor, awaiting an editor's blessing.</summary>
    Requested,
}

/// <summary>
/// One meal. Identity is the (date, slot) pair it sits at -- entries carry no id,
/// by design, so the YAML stays hand-editable.
/// </summary>
public sealed record MenuEntry
{
    public required string Title { get; init; }
    public string? Notes { get; init; }
    public IReadOnlyList<string> Links { get; init; } = [];
    public EntryStatus Status { get; init; } = EntryStatus.Planned;
    public string? RequestedBy { get; init; }

    /// <summary>Who is eating it: <see cref="PersonDefinition.Key"/>s, in config order. Stored as <c>who:</c>.</summary>
    public IReadOnlyList<string> Eaters { get; init; } = [];

    /// <summary>Its ingredients are in the shopping cart. Ticked in edit mode, stored as <c>inCart: true</c>.</summary>
    public bool InCart { get; init; }

    /// <summary>Eaten out -- restaurant, friends, school -- so nothing to cook or buy. Stored as <c>eatingOut: true</c>.</summary>
    public bool EatingOut { get; init; }

    /// <summary>
    /// The exact shop products to order for it, written by whoever planned the
    /// meal. Stored as <c>articles:</c>, omitted when empty.
    /// </summary>
    public IReadOnlyList<MenuArticle> Articles { get; init; } = [];
}

/// <summary>
/// One product to order for a meal: what it is called in the shop, where to find
/// it, and how many. Only the title is required -- a hand-written list may be
/// just names.
/// </summary>
public sealed record MenuArticle
{
    public required string Title { get; init; }

    /// <summary>The product page, so ordering it is one tap.</summary>
    public string? Url { get; init; }

    /// <summary>Free text: "1", "2 x 250 g", "un sachet".</summary>
    public string? Quantity { get; init; }

    /// <summary>
    /// The shopping list it is bought on: a key of config <c>shopping.lists</c>
    /// ("delhaize", "others"...). Null is the weekly list, and so is a key config
    /// does not know (see <see cref="MenuArticleLists"/>). Stored as <c>list:</c>,
    /// omitted for the weekly list.
    /// </summary>
    public string? List { get; init; }
}

/// <summary>
/// Which shopping list an article goes on. One place for the rule, since the
/// server filters by it and the entry dialog preselects by it.
/// </summary>
public static class MenuArticleLists
{
    /// <summary>
    /// The list config has under that key, else the weekly list: an article
    /// without a list, or with one nobody configured, is bought with the week.
    /// Null only when config has no weekly list and the key matches nothing.
    /// </summary>
    public static ShoppingListDefinition? Resolve(IEnumerable<ShoppingListDefinition> lists, string? key)
    {
        var all = lists as IReadOnlyCollection<ShoppingListDefinition> ?? [.. lists];

        return Find(all, key) ?? all.FirstOrDefault(l => l.Weekly);
    }

    /// <summary>A key config knows. No key at all counts as known: it is the default.</summary>
    public static bool IsKnown(IEnumerable<ShoppingListDefinition> lists, string? key) =>
        string.IsNullOrWhiteSpace(key) || Find(lists, key) is not null;

    /// <summary>
    /// What to store for a key a client sent: null for the weekly list (absent or
    /// named), the configured key otherwise, compared without case. False when
    /// config has no such list.
    /// </summary>
    public static bool TryNormalize(IEnumerable<ShoppingListDefinition> lists, string? key, out string? stored)
    {
        stored = null;

        if (string.IsNullOrWhiteSpace(key))
        {
            return true;
        }

        if (Find(lists, key) is not { } list)
        {
            return false;
        }

        stored = list.Weekly ? null : list.Key;
        return true;
    }

    private static ShoppingListDefinition? Find(IEnumerable<ShoppingListDefinition> lists, string? key) =>
        string.IsNullOrWhiteSpace(key)
            ? null
            : lists.FirstOrDefault(l => string.Equals(l.Key, key.Trim(), StringComparison.OrdinalIgnoreCase));
}

/// <summary>
/// Everything sitting at one (date, slot). Normally exactly one entry; more than
/// one is the flagged duplicate state the UI must surface rather than silently merge.
/// </summary>
public sealed record MenuCell
{
    public required DateOnly Date { get; init; }
    public required string Slot { get; init; }
    public IReadOnlyList<MenuEntry> Entries { get; init; } = [];

    public bool IsEmpty => Entries.Count == 0;

    /// <summary>True when this cell holds more than one entry -- render the error badge.</summary>
    public bool IsDuplicated => Entries.Count > 1;
}

/// <summary>A day's worth of cells, one per configured slot (empty ones included).</summary>
public sealed record MenuDay
{
    public required DateOnly Date { get; init; }
    public IReadOnlyList<MenuCell> Cells { get; init; } = [];
}

/// <summary>An undated "any day" request. Addressed by ordinal, guarded by title.</summary>
public sealed record MenuRequest
{
    public required int Ordinal { get; init; }
    public required string Title { get; init; }
    public string? Notes { get; init; }
    public string? By { get; init; }
    public DateOnly? CreatedAt { get; init; }
}

/// <summary>
/// A problem found while loading the data files. Surfaced in the UI instead of
/// throwing, so a hand-edited file can never take the whole app down.
/// </summary>
public sealed record DataIssue
{
    public required string Message { get; init; }
    public string? File { get; init; }
    public DateOnly? Date { get; init; }
    public string? Slot { get; init; }
}

/// <summary>Response for a date range: the days, any undated requests, and anything wrong.</summary>
public sealed record MenuRangeResponse
{
    public required DateOnly From { get; init; }
    public required DateOnly To { get; init; }
    public IReadOnlyList<MenuDay> Days { get; init; } = [];
    public IReadOnlyList<MenuRequest> Requests { get; init; } = [];
    public IReadOnlyList<DataIssue> Issues { get; init; } = [];

    /// <summary>Content hash of the files backing this range, used as an ETag.</summary>
    public string? Version { get; init; }
}
