using KitchenCore.Core.Menu;
using KitchenCore.Shared;

namespace KitchenCore.Core.Shopping;

/// <summary>
/// The articles of the meals a list buys for, as its tab shows them beside its
/// own items: one group per meal, with the meal's <c>inCart</c> flag as the tick
/// for the group, and only the articles meant for that list.
///
/// Which meals: on the weekly list, those its trip covers (CoversFrom..CoversTo);
/// on an ad hoc list, which has no dates, those from today over
/// <see cref="AdHocWindowDays"/> days. A meal whose articles go on two lists shows
/// on both tabs, each with its own share.
///
/// Nothing is copied onto the shopping list. The articles live on the meals, so
/// moving a meal to another day moves its articles into whichever trip covers
/// that day, with nothing to keep in step.
/// </summary>
public sealed class ShoppingMenuArticlesView(MenuStore menu, ShoppingStore shopping)
{
    /// <summary>How far ahead an ad hoc list looks for meals, today included.</summary>
    public const int AdHocWindowDays = ShoppingListMenuArticles.WindowDays;

    /// <summary>
    /// The meals with weekly-list articles in the trip's CoversFrom..CoversTo, in
    /// date then slot order. Each article carries its list, resolved: an article
    /// without one, or with a key config does not know, is the weekly list's.
    /// </summary>
    public ShoppingMenuArticles For(DateOnly anyDayOfWeek)
    {
        var session = shopping.Session(anyDayOfWeek);
        var trip = session.Trip;
        var weekly = shopping.WeeklyList()?.Key;

        // A hand-set span could be anything; a range is capped like every other.
        var to = trip.CoversTo.DayNumber - trip.CoversFrom.DayNumber > 60 ? trip.CoversFrom.AddDays(60) : trip.CoversTo;

        return new ShoppingMenuArticles
        {
            Week = session.Week,
            CoversFrom = trip.CoversFrom,
            CoversTo = trip.CoversTo,
            List = weekly,
            Meals = weekly is null ? [] : Meals(trip.CoversFrom, to, weekly),
        };
    }

    /// <summary>The meals with articles for the ad hoc list <paramref name="list"/>, from <paramref name="today"/> on.</summary>
    public ShoppingListMenuArticles ForList(string list, DateOnly today)
    {
        var to = today.AddDays(AdHocWindowDays - 1);

        return new ShoppingListMenuArticles
        {
            List = list,
            From = today,
            To = to,
            Meals = Meals(today, to, list),
        };
    }

    /// <summary>
    /// Ticks a meal's group on the weekly list (or unticks it): sets the meal's
    /// own <c>inCart</c>, the same flag the menu grid shows. Only a meal this trip
    /// covers, found at its (date, slot, index) with the title it was shown with;
    /// anything else is <see cref="ShoppingRefusal.NotFound"/>, since the menu moved on.
    /// </summary>
    public Task<(ShoppingRefusal Refusal, MenuWriteResult? Write)> SetInCartAsync(
        DateOnly anyDayOfWeek,
        ShoppingMealInCart change,
        CancellationToken cancellationToken = default)
    {
        var trip = shopping.Session(anyDayOfWeek).Trip;

        return SetInCartWithinAsync(trip.CoversFrom, trip.CoversTo, change, cancellationToken);
    }

    /// <summary>The same tick from an ad hoc list's tab: only a meal in its window from <paramref name="today"/>.</summary>
    public Task<(ShoppingRefusal Refusal, MenuWriteResult? Write)> SetInCartForListAsync(
        DateOnly today,
        ShoppingMealInCart change,
        CancellationToken cancellationToken = default) =>
        SetInCartWithinAsync(today, today.AddDays(AdHocWindowDays - 1), change, cancellationToken);

    private async Task<(ShoppingRefusal Refusal, MenuWriteResult? Write)> SetInCartWithinAsync(
        DateOnly from,
        DateOnly to,
        ShoppingMealInCart change,
        CancellationToken cancellationToken)
    {
        if (change.Date < from || change.Date > to)
        {
            return (ShoppingRefusal.NotFound, null);
        }

        var range = menu.LoadRange(change.Date, change.Date);
        var cell = range.Days.Single().Cells
            .FirstOrDefault(c => string.Equals(c.Slot, change.Slot, StringComparison.OrdinalIgnoreCase));

        if (cell is null || change.EntryIndex < 0 || change.EntryIndex >= cell.Entries.Count ||
            !string.Equals(cell.Entries[change.EntryIndex].Title, change.Title, StringComparison.Ordinal))
        {
            return (ShoppingRefusal.NotFound, null);
        }

        var entry = cell.Entries[change.EntryIndex];

        if (entry.InCart == change.InCart)
        {
            return (ShoppingRefusal.None, null);
        }

        var write = await menu.UpsertAsync(
            change.Date, cell.Slot, entry with { InCart = change.InCart }, change.EntryIndex, range.Version, cancellationToken);

        // Changed between reading it and writing it: as gone as a moved meal.
        return (write.Conflict ? ShoppingRefusal.NotFound : ShoppingRefusal.None, write);
    }

    /// <summary>The meals in from..to with articles for <paramref name="list"/>, each with only those, list resolved.</summary>
    private List<ShoppingMenuMeal> Meals(DateOnly from, DateOnly to, string list)
    {
        var meals = new List<ShoppingMenuMeal>();

        if (to < from)
        {
            return meals;
        }

        var lists = shopping.Definitions;

        foreach (var day in menu.LoadRange(from, to).Days)
        {
            foreach (var cell in day.Cells)
            {
                for (var index = 0; index < cell.Entries.Count; index++)
                {
                    var entry = cell.Entries[index];
                    var articles = entry.Articles
                        .Select(a => a with { List = MenuArticleLists.Resolve(lists, a.List)?.Key })
                        .Where(a => a.List == list)
                        .ToList();

                    if (articles.Count == 0)
                    {
                        continue;
                    }

                    meals.Add(new ShoppingMenuMeal
                    {
                        Date = day.Date,
                        Slot = cell.Slot,
                        EntryIndex = index,
                        Title = entry.Title,
                        InCart = entry.InCart,
                        Articles = articles,
                    });
                }
            }
        }

        return meals;
    }
}
