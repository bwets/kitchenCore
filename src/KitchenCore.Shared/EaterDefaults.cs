namespace KitchenCore.Shared;

/// <summary>
/// Who usually eats a slot on some days: "weekend lunches, everyone". Config,
/// read top to bottom, first match wins -- so the specific rules go above the
/// general ones.
/// </summary>
public sealed record EaterRule
{
    public required string Slot { get; init; }

    /// <summary>The days it applies to. Empty: every day.</summary>
    public List<DayOfWeek> Days { get; init; } = [];

    /// <summary><see cref="PersonDefinition.Key"/>s.</summary>
    public List<string> Who { get; init; } = [];

    public bool Matches(DateOnly date, string slot) =>
        string.Equals(Slot, slot, StringComparison.OrdinalIgnoreCase) &&
        (Days.Count == 0 || Days.Contains(date.DayOfWeek));
}

public static class EaterDefaults
{
    /// <summary>Who is presumed to eat at (date, slot): the first matching rule's people, or nobody.</summary>
    public static IReadOnlyList<string> For(IEnumerable<EaterRule> rules, DateOnly date, string slot) =>
        rules.FirstOrDefault(r => r.Matches(date, slot))?.Who ?? [];

    /// <summary>
    /// This family's rhythm, used when app.yaml says nothing: everyone at the
    /// weekend lunch, G and A on Tuesday and Friday lunch, G on other lunches,
    /// A, O and C at every dinner.
    /// </summary>
    public static List<EaterRule> BuiltIn() =>
    [
        new() { Slot = "lunch", Days = [DayOfWeek.Saturday, DayOfWeek.Sunday], Who = ["G", "A", "O", "C"] },
        new() { Slot = "lunch", Days = [DayOfWeek.Tuesday, DayOfWeek.Friday], Who = ["G", "A"] },
        new() { Slot = "lunch", Who = ["G"] },
        new() { Slot = "dinner", Who = ["A", "O", "C"] },
    ];
}
