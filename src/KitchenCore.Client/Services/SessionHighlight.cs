using KitchenCore.Shared;

namespace KitchenCore.Client.Services;

/// <summary>
/// The planning highlight, one rule for the grid and the list. In edit mode, a
/// slot inside the shopping session being planned is tinted, and outlined in
/// red while something is left to do: deciding it, or getting its ingredients in
/// the cart. An empty lunch or dinner counts; an empty snack does not -- most
/// days have none, and that is not something left to do. Reading mode shows the
/// menu, not the to-do list.
/// </summary>
public static class SessionHighlight
{
    public static string? ClassFor(bool editing, ShoppingTrip? session, DateOnly date, SlotDefinition slot, MenuCell? cell)
    {
        if (!editing || session is null || !session.Covers(date))
        {
            return null;
        }

        var undefined = cell is null || cell.IsEmpty
            ? !SlotVisibility.IsOptional(slot)
            : cell.Entries.Any(e => !MenuCompleteness.IsDone(e));

        return undefined ? "is-in-session is-undefined" : "is-in-session";
    }
}
