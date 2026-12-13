namespace KitchenCore.Shared;

/// <summary>
/// Whether a meal is decided enough to shop for: it has a real title (not blank,
/// not the "?" people write as a placeholder) and somebody is down to eat it.
/// What the menu outlines in red inside the shopping session being prepared.
/// </summary>
public static class MenuCompleteness
{
    public static bool IsDefined(MenuEntry entry) =>
        !IsPlaceholder(entry.Title) && entry.Eaters.Count > 0;

    /// <summary>
    /// Nothing left to do for the shopping: decided, and its ingredients ticked
    /// as in the cart. Until then the meal stays outlined in its session.
    /// </summary>
    /// <remarks>
    /// A meal eaten out has nothing to buy and need not be named: only who is
    /// eating still matters, since that is who is not at the table.
    /// </remarks>
    public static bool IsDone(MenuEntry entry) =>
        entry.EatingOut ? entry.Eaters.Count > 0 : IsDefined(entry) && entry.InCart;

    public static bool IsPlaceholder(string? title) =>
        string.IsNullOrWhiteSpace(title) || title.Trim().Trim('?').Length == 0;
}
