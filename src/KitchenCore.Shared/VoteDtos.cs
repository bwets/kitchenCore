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
    /// <summary>Words that, alone, say no dish was cooked: leftovers, sandwiches, a delivery.</summary>
    private static readonly HashSet<string> NotDishes =
    [
        .. new[] { "restes", "tartines", "wolt", "et", "ou", "and", "or" }.Select(ShoppingTitles.Key),
    ];

    public static string Key(string title) => ShoppingTitles.Key(title);

    /// <summary>
    /// A title that stands in for a meal rather than naming a dish -- "Restes",
    /// "Restes / Tartines", "WOLT", "?", nothing -- and so has nothing to rate.
    /// </summary>
    public static bool IsPlaceholder(string? title)
    {
        var words = string.IsNullOrWhiteSpace(title) ? [] : Key(title).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        return words.All(NotDishes.Contains);
    }
}

/// <summary>
/// One row of the lunch votes page (GET /api/menu/votes/lunch-dishes): a dish
/// served at lunch, grouped by <see cref="DishTitles.Key"/>, with its rating.
/// </summary>
public sealed record LunchDish
{
    /// <summary>The title as most recently served (or voted, for a dish no meal on file has).</summary>
    public required string Title { get; init; }

    public required string Key { get; init; }

    /// <summary>Lunches on file it was served at, up to today.</summary>
    public int TimesServed { get; init; }

    public DateOnly? LastServed { get; init; }

    /// <summary>Every counted vote, named or not; 0 when none.</summary>
    public double Average { get; init; }

    public int Count { get; init; }

    /// <summary>Per person key, for the people who rated it under their name.</summary>
    public Dictionary<string, VoteTally> ByPerson { get; init; } = [];
}

/// <summary>
/// The lunch votes page's order for one person: the dishes they like best first
/// (5 stars, then 4, then 3), then the ones they have not rated (best overall
/// average, then most served), then the ones they rated 1 or 2, lowest last.
/// </summary>
public static class LunchDishOrder
{
    /// <summary>From this many stars a rated dish sorts above the unrated ones.</summary>
    public const int LikedFrom = 3;

    /// <summary>The person's rating of the dish (their average, if hand-editing left several), or null.</summary>
    public static double? RatingOf(LunchDish dish, string? person) =>
        person is null
            ? null
            : dish.ByPerson
                .Where(p => string.Equals(p.Key, person, StringComparison.OrdinalIgnoreCase) && p.Value.Count > 0)
                .Select(p => (double?)p.Value.Average)
                .FirstOrDefault();

    /// <summary>The person's rating in whole stars, for the star control; null when not rated.</summary>
    public static int? StarsOf(LunchDish dish, string? person) =>
        RatingOf(dish, person) is { } rating ? (int)Math.Round(rating, MidpointRounding.AwayFromZero) : null;

    public static IReadOnlyList<LunchDish> For(IEnumerable<LunchDish> dishes, string? person) =>
    [
        .. dishes
            .Select(d => (Dish: d, Rating: RatingOf(d, person)))
            .OrderBy(d => d.Rating switch { null => 1, >= LikedFrom => 0, _ => 2 })
            .ThenByDescending(d => d.Rating ?? 0)
            .ThenByDescending(d => d.Dish.Average)
            .ThenByDescending(d => d.Dish.TimesServed)
            .ThenBy(d => d.Dish.Title, StringComparer.CurrentCultureIgnoreCase)
            .Select(d => d.Dish),
    ];
}
