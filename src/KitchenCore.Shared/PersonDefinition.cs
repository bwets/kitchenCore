namespace KitchenCore.Shared;

/// <summary>
/// Somebody who eats at the table. Config, like the slots: the family is set in
/// app.yaml, and a meal records who is eating it by <see cref="Key"/> -- the
/// initial the grid shows ("G", "A", ...).
/// </summary>
public sealed record PersonDefinition
{
    /// <summary>Short and stable: what the menu files store and the chips show.</summary>
    public required string Key { get; init; }

    /// <summary>The full name, for a tooltip. Optional.</summary>
    public string? Name { get; init; }

    public string Display => string.IsNullOrWhiteSpace(Name) ? Key : Name;
}
