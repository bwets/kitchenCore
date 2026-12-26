namespace KitchenCore.Shared;

/// <summary>
/// Body of POST /api/menu/votes: 1 to 5 stars for a dish.
///
/// Deliberately carries nothing about the device that sent it. <see cref="By"/>
/// is whoever the voter says they are, among the configured people, or nobody.
/// </summary>
public sealed record NewVote
{
    /// <summary>The dish, as it was titled on the menu.</summary>
    public required string Title { get; init; }

    /// <summary>1 to 5.</summary>
    public required int Stars { get; init; }

    /// <summary>A configured person's key ("G"), or null for an anonymous vote.</summary>
    public string? By { get; init; }

    /// <summary>The dated meal the vote was given from, if any.</summary>
    public DateOnly? Date { get; init; }

    public string? Slot { get; init; }
}

/// <summary>How many votes, and their average.</summary>
public sealed record VoteTally
{
    public int Count { get; init; }

    /// <summary>0 when there are no votes.</summary>
    public double Average { get; init; }
}

/// <summary>
/// A dish's rating: every vote for it, whatever day it was served, matched by
/// <see cref="DishTitles.Key"/>.
/// </summary>
public sealed record DishRating
{
    /// <summary>The title as most recently voted.</summary>
    public required string Title { get; init; }

    /// <summary>The loose key the votes were grouped by.</summary>
    public required string Key { get; init; }

    public int Count { get; init; }

    public double Average { get; init; }

    /// <summary>Per person key, for the people who voted under their name.</summary>
    public Dictionary<string, VoteTally> ByPerson { get; init; } = [];

    public VoteTally Anonymous { get; init; } = new();

    /// <summary>Day of the latest vote.</summary>
    public DateOnly? LastVote { get; init; }
}

/// <summary>
/// When two dish titles are the same dish: the same loose comparison as the
/// shopping list (case, accents, spacing, a plural s/x), so "Gratin dauphinois"
/// on two dates shares one rating.
/// </summary>
public static class DishTitles
{
    public static string Key(string title) => ShoppingTitles.Key(title);
}
