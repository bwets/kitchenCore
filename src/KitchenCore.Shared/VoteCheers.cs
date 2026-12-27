namespace KitchenCore.Shared;

/// <summary>
/// The playful line shown after a dish vote, picked at random from the pool for
/// the stars given, and the prompts that ask for a first vote. The texts live in
/// <c>VoteCheers.Messages.cs</c>, one table per language: add a line to a pool,
/// or a language as a new table plus a line in <see cref="Tables"/>. Kept out of
/// the resx files, where a hundred near-identical keys would bury the real
/// strings, and here rather than in the client so the picker is testable.
/// </summary>
public static partial class VoteCheers
{
    /// <summary>The pool of prompts for a dish not voted on yet; 1 to 5 are the stars.</summary>
    public const int Prompt = 0;

    /// <summary>The language used when the current one has no table.</summary>
    public const string FallbackLanguage = "en";

    /// <summary>
    /// The messages for <paramref name="pool"/> (<see cref="Prompt"/> or 1-5
    /// stars) in <paramref name="culture"/> ("fr", "fr-LU", ...), falling back to
    /// English when the language has no table. Empty for any other pool.
    /// </summary>
    public static IReadOnlyList<string> Pool(int pool, string? culture)
    {
        var language = Language(culture);
        var table = Tables.TryGetValue(language, out var found) ? found : Tables[FallbackLanguage];

        return table.TryGetValue(pool, out var messages) ? messages : [];
    }

    /// <summary>
    /// A random message from the pool, never <paramref name="last"/> when the
    /// pool holds anything else, so the same line does not come twice in a row.
    /// Null when there is no such pool (stars outside 1-5).
    /// </summary>
    public static string? Pick(int pool, string? culture, string? last, Random random)
    {
        var messages = Pool(pool, culture);

        if (messages.Count == 0)
        {
            return null;
        }

        var lastIndex = last is null ? -1 : IndexOf(messages, last);

        if (lastIndex < 0 || messages.Count == 1)
        {
            return messages[random.Next(messages.Count)];
        }

        // Draw among the others: skip over the last one.
        var index = random.Next(messages.Count - 1);
        return messages[index >= lastIndex ? index + 1 : index];
    }

    /// <summary>A face for the stars given; empty for anything else.</summary>
    public static string Emoji(int stars) => stars switch
    {
        5 => "😍",
        4 => "😋",
        3 => "🙂",
        2 => "😕",
        1 => "🙈",
        _ => string.Empty,
    };

    private static string Language(string? culture)
    {
        if (string.IsNullOrWhiteSpace(culture))
        {
            return FallbackLanguage;
        }

        var dash = culture.IndexOfAny(['-', '_']);
        return (dash > 0 ? culture[..dash] : culture).Trim().ToLowerInvariant();
    }

    private static int IndexOf(IReadOnlyList<string> messages, string message)
    {
        for (var i = 0; i < messages.Count; i++)
        {
            if (string.Equals(messages[i], message, StringComparison.Ordinal))
            {
                return i;
            }
        }

        return -1;
    }
}
