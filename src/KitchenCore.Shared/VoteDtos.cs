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

    /// <summary>The votes given without a name.</summary>
    public VoteTally Anonymous { get; init; } = new();
}

/// <summary>
/// One anonymous vote, for an admin who wants to remove it
/// (GET /api/menu/votes/anonymous?title=...). Votes have no ids, so it is
/// addressed like a request or a shopping item: its <see cref="Ordinal"/> in
/// votes.yaml, guarded by the dish, the stars and the day, so a file that moved
/// meanwhile cannot make the wrong vote go.
/// </summary>
public sealed record AnonymousVote
{
    /// <summary>0-based position in votes.yaml's sequence.</summary>
    public required int Ordinal { get; init; }

    public required int Stars { get; init; }

    /// <summary>The day it was given, if the file says.</summary>
    public DateOnly? At { get; init; }

    /// <summary>The dated meal it was given from, if any.</summary>
    public DateOnly? Meal { get; init; }

    public string? Slot { get; init; }
}

/// <summary>Which rows the lunch votes page shows, relative to the person voting.</summary>
public enum LunchDishFilter
{
    All,
    Rated,
    NotRated,
}

/// <summary>
/// The lunch votes page's filter and sort, for whoever is voting.
///
/// The sort key is the person's own rating of the dish. Descending: their best
/// first; ascending: their worst first. Ties go by the overall average, then by
/// times served, in the same direction, then by title. Dishes the person has not
/// rated have no place in that ranking, so they come **after** the rated ones in
/// both directions, best overall average and most served first -- the likeliest
/// next ones to rate.
///
/// With nobody named (an Anonymous voter) the sort key is the overall average,
/// a dish nobody voted for counts as not rated, and the filter does not apply.
/// </summary>
public static class LunchDishOrder
{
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

    /// <summary>
    /// The dishes to show, in order. <paramref name="person"/> null is an
    /// anonymous voter: ranked by the overall average, never filtered.
    /// </summary>
    public static IReadOnlyList<LunchDish> For(
        IEnumerable<LunchDish> dishes,
        string? person,
        LunchDishFilter filter = LunchDishFilter.All,
        bool ascending = false)
    {
        var keyed = dishes
            .Select(d => (Dish: d, Key: SortKey(d, person)))
            .Where(d => person is null || filter switch
            {
                LunchDishFilter.Rated => d.Key is not null,
                LunchDishFilter.NotRated => d.Key is null,
                _ => true,
            })
            .ToList();

        var rated = keyed.Where(d => d.Key is not null);

        var ranked = ascending
            ? rated.OrderBy(d => d.Key).ThenBy(d => d.Dish.Average).ThenBy(d => d.Dish.TimesServed)
            : rated.OrderByDescending(d => d.Key).ThenByDescending(d => d.Dish.Average).ThenByDescending(d => d.Dish.TimesServed);

        var unrated = keyed
            .Where(d => d.Key is null)
            .OrderByDescending(d => d.Dish.Average)
            .ThenByDescending(d => d.Dish.TimesServed)
            .ThenBy(d => d.Dish.Title, StringComparer.CurrentCultureIgnoreCase);

        return
        [
            .. ranked.ThenBy(d => d.Dish.Title, StringComparer.CurrentCultureIgnoreCase).Select(d => d.Dish),
            .. unrated.Select(d => d.Dish),
        ];
    }

    /// <summary>What the dish is ranked by: the person's rating, or with nobody named the overall average.</summary>
    private static double? SortKey(LunchDish dish, string? person) =>
        person is null ? (dish.Count > 0 ? dish.Average : null) : RatingOf(dish, person);
}
