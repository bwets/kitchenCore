using KitchenCore.Shared;

namespace KitchenCore.Tests;

/// <summary>The playful lines after a dish vote, and the prompts before one.</summary>
public class VoteCheersTests
{
    private static readonly string[] Languages = ["fr", "en"];

    [Theory]
    [InlineData("fr")]
    [InlineData("en")]
    public void Every_language_has_long_pools(string language)
    {
        var total = 0;

        for (var stars = 1; stars <= 5; stars++)
        {
            var pool = VoteCheers.Pool(stars, language);
            Assert.True(pool.Count >= 20, $"{language} {stars} stars: {pool.Count} messages");
            total += pool.Count;
        }

        Assert.True(total >= 100, $"{language}: {total} vote messages");
        Assert.True(VoteCheers.Pool(VoteCheers.Prompt, language).Count >= 20, $"{language}: too few prompts");
    }

    [Theory]
    [InlineData("fr")]
    [InlineData("en")]
    public void No_message_appears_twice_in_a_language(string language)
    {
        var all = Enumerable.Range(0, 6).SelectMany(pool => VoteCheers.Pool(pool, language)).ToList();

        var repeated = all.GroupBy(m => m.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).Select(g => g.Key);
        Assert.Empty(repeated);
        Assert.DoesNotContain(all, string.IsNullOrWhiteSpace);
    }

    [Fact]
    public void The_two_languages_differ()
    {
        Assert.NotEqual(VoteCheers.Pool(5, "fr"), VoteCheers.Pool(5, "en"));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(VoteCheers.Prompt)]
    public void Pick_draws_from_the_pool_for_the_stars(int pool)
    {
        var random = new Random(42);

        foreach (var language in Languages)
        {
            var messages = VoteCheers.Pool(pool, language);

            for (var i = 0; i < 50; i++)
            {
                Assert.Contains(VoteCheers.Pick(pool, language, null, random), messages);
            }
        }
    }

    [Fact]
    public void Pick_never_repeats_the_last_message()
    {
        var random = new Random(7);
        string? last = null;

        for (var i = 0; i < 2000; i++)
        {
            var stars = i % 5 + 1;

            // The same pool twice in a row most of the time, which is where a repeat could happen.
            var pool = i % 3 == 0 ? stars : (last is null ? 5 : PoolOf(last));
            var next = VoteCheers.Pick(pool, "fr", last, random);

            Assert.NotNull(next);
            Assert.NotEqual(last, next);
            last = next;
        }
    }

    [Fact]
    public void Pick_still_reaches_every_message()
    {
        var random = new Random(3);
        var pool = VoteCheers.Pool(1, "en");
        var seen = new HashSet<string>();
        string? last = null;

        for (var i = 0; i < 5000; i++)
        {
            last = VoteCheers.Pick(1, "en", last, random)!;
            seen.Add(last);
        }

        Assert.Equal(pool.Count, seen.Count);
    }

    [Theory]
    [InlineData("fr-LU", "fr")]
    [InlineData("FR", "fr")]
    [InlineData("en-GB", "en")]
    [InlineData("de", "en")]
    [InlineData("de-DE", "en")]
    [InlineData("", "en")]
    [InlineData(null, "en")]
    public void A_culture_without_a_table_falls_back_to_English(string? culture, string expected)
    {
        Assert.Equal(VoteCheers.Pool(4, expected), VoteCheers.Pool(4, culture));
        Assert.Contains(VoteCheers.Pick(4, culture, null, new Random(1)), VoteCheers.Pool(4, expected));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(6)]
    [InlineData(7)]
    public void Stars_outside_the_scale_give_nothing(int stars)
    {
        Assert.Empty(VoteCheers.Pool(stars, "fr"));
        Assert.Null(VoteCheers.Pick(stars, "fr", null, new Random(1)));
        Assert.Equal(string.Empty, VoteCheers.Emoji(stars));
    }

    [Fact]
    public void Each_rating_has_its_face()
    {
        Assert.Equal(["🙈", "😕", "🙂", "😋", "😍"], Enumerable.Range(1, 5).Select(VoteCheers.Emoji));
    }

    private static int PoolOf(string message) =>
        Enumerable.Range(0, 6).First(pool => VoteCheers.Pool(pool, "fr").Contains(message));
}
