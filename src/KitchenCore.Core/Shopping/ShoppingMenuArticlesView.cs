using KitchenCore.Core.Menu;
using KitchenCore.Shared;

namespace KitchenCore.Core.Shopping;

/// <summary>
/// The articles of the meals a week's trip buys for, as the weekly list shows
/// them beside its own items: one group per meal, with the meal's <c>inCart</c>
/// flag as the tick for the group.
///
/// Nothing is copied onto the shopping list. The articles live on the meals, so
/// moving a meal to another day moves its articles into whichever trip covers
/// that day, with nothing to keep in step.
/// </summary>
public sealed class ShoppingMenuArticlesView(MenuStore menu, ShoppingStore shopping)
{
    /// <summary>The meals with articles in the trip's CoversFrom..CoversTo, in date then slot order.</summary>
    public ShoppingMenuArticles For(DateOnly anyDayOfWeek)
    {
        var session = shopping.Session(anyDayOfWeek);
        var trip = session.Trip;
        var meals = new List<ShoppingMenuMeal>();

        // A hand-set span could be anything; a range is capped like every other.
        var to = trip.CoversTo.DayNumber - trip.CoversFrom.DayNumber > 60 ? trip.CoversFrom.AddDays(60) : trip.CoversTo;

        if (to >= trip.CoversFrom)
        {
            foreach (var day in menu.LoadRange(trip.CoversFrom, to).Days)
            {
                foreach (var cell in day.Cells)
                {
                    for (var index = 0; index < cell.Entries.Count; index++)
                    {
                        var entry = cell.Entries[index];

                        if (entry.Articles.Count == 0)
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
                            Articles = entry.Articles,
                        });
                    }
                }
            }
        }

        return new ShoppingMenuArticles
        {
            Week = session.Week,
            CoversFrom = trip.CoversFrom,
            CoversTo = trip.CoversTo,
            Meals = meals,
        };
    }

    /// <summary>
    /// Ticks a meal's group (or unticks it): sets the meal's own <c>inCart</c>, the
    /// same flag the menu grid shows. Only a meal this trip covers, found at its
    /// (date, slot, index) with the title it was shown with; anything else is
    /// <see cref="ShoppingRefusal.NotFound"/>, since the menu moved on.
    /// </summary>
    public async Task<(ShoppingRefusal Refusal, MenuWriteResult? Write)> SetInCartAsync(
        DateOnly anyDayOfWeek,
        ShoppingMealInCart change,
        CancellationToken cancellationToken = default)
    {
        var trip = shopping.Session(anyDayOfWeek).Trip;

        if (!trip.Covers(change.Date))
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
}
