using KitchenCore.Shared;

namespace KitchenCore.Core.Menu;

/// <summary>
/// The dishes the lunch votes page lists: what was served at <see cref="Slot"/>,
/// one row per <see cref="DishTitles.Key"/>, with its rating.
///
/// Which dishes: those served at lunch over the last <see cref="HistoryDays"/>
/// days, plus older lunches that have votes, plus dishes voted on from a lunch
/// that no meal on file carries any more. Meals eaten out, and titles that are
/// not dishes (<see cref="DishTitles.IsPlaceholder"/>: "Restes", "WOLT", "?"),
/// are left out. Planned lunches still to come are not "served" yet.
/// </summary>
public sealed class LunchDishesView(MenuStore menu, VoteStore votes)
{
    public const string Slot = "lunch";

    /// <summary>How far back a dish without votes still shows.</summary>
    public const int HistoryDays = 365;

    /// <summary>Sorted by title; the page orders them for the person voting (<see cref="LunchDishOrder"/>).</summary>
    public IReadOnlyList<LunchDish> List(DateOnly today)
    {
        var served = menu.AllDays()
            .Where(d => d.Date <= today)
            .SelectMany(d => d.ForSlot(Slot).Select(s => (d.Date, s.Entry)))
            .Where(s => !s.Entry.EatingOut && !DishTitles.IsPlaceholder(s.Entry.Title))
            .GroupBy(s => DishTitles.Key(s.Entry.Title))
            .ToDictionary(g => g.Key, g => g.ToList());

        var ratings = votes.Ratings().ToDictionary(r => r.Key);

        var votedAtLunch = votes.Records()
            .Where(r => string.Equals(r.Slot?.Trim(), Slot, StringComparison.OrdinalIgnoreCase) && !string.IsNullOrWhiteSpace(r.Dish))
            .Select(r => DishTitles.Key(r.Dish!))
            .Where(key => ratings.TryGetValue(key, out var rating) && !DishTitles.IsPlaceholder(rating.Title));

        var since = today.AddDays(-HistoryDays);

        var keys = served
            .Where(s => s.Value.Max(m => m.Date) >= since || ratings.ContainsKey(s.Key))
            .Select(s => s.Key)
            .Union(votedAtLunch);

        return
        [
            .. keys
                .Select(key =>
                {
                    var meals = served.GetValueOrDefault(key) ?? [];
                    var rating = ratings.GetValueOrDefault(key);

                    // The latest serving names it, as the latest vote names a rating.
                    var latest = meals.Count == 0 ? (DateOnly?)null : meals.Max(m => m.Date);
                    var title = meals.Count == 0 ? rating!.Title : meals.Last(m => m.Date == latest).Entry.Title.Trim();

                    return new LunchDish
                    {
                        Title = title,
                        Key = key,
                        TimesServed = meals.Select(m => m.Date).Distinct().Count(),
                        LastServed = latest,
                        Average = rating?.Average ?? 0,
                        Count = rating?.Count ?? 0,
                        ByPerson = rating?.ByPerson ?? [],
                        Anonymous = rating?.Anonymous ?? new VoteTally(),
                    };
                })
                .OrderBy(d => d.Title, StringComparer.CurrentCultureIgnoreCase),
        ];
    }
}
