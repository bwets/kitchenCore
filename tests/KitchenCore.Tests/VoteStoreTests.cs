using KitchenCore.Core.Menu;
using KitchenCore.Shared;

namespace KitchenCore.Tests;

/// <summary>
/// Dish votes: what is accepted, how they add up per dish, and what the file
/// looks like -- above all, that nothing in it says which device voted.
/// </summary>
public class VoteStoreTests
{
    private static readonly DateOnly Today = new(2026, 12, 30);

    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    [InlineData(-1)]
    public void Stars_outside_one_to_five_are_refused(int stars)
    {
        using var scenario = FixtureScenario.Open("empty");

        var (vote, error) = scenario.Votes.Validate(new NewVote { Title = "Gratin", Stars = stars });

        Assert.Null(vote);
        Assert.NotNull(error);
    }

    [Fact]
    public void A_voter_must_be_a_configured_person_or_nobody()
    {
        using var scenario = FixtureScenario.Open("empty");

        Assert.Null(scenario.Votes.Validate(new NewVote { Title = "Gratin", Stars = 4, By = "Kitchen tablet" }).Vote);
        Assert.Null(scenario.Votes.Validate(new NewVote { Title = "  ", Stars = 4 }).Vote);

        // The person's key as config spells it; blank is anonymous.
        Assert.Equal("G", scenario.Votes.Validate(new NewVote { Title = "Gratin", Stars = 4, By = "g" }).Vote!.By);
        Assert.Null(scenario.Votes.Validate(new NewVote { Title = "Gratin", Stars = 4, By = " " }).Vote!.By);
    }

    [Fact]
    public async Task Votes_add_up_per_dish_by_a_loose_title()
    {
        using var scenario = FixtureScenario.Open("empty");

        await VoteAsync(scenario, "Gratin dauphinois", 5, "G");
        await VoteAsync(scenario, "gratin  Dauphinois", 4, "O");
        await VoteAsync(scenario, "Gratins dauphinois", 2, "A");
        await VoteAsync(scenario, "Gratín dauphinois", 3, null);
        await VoteAsync(scenario, "Chili", 1, null);

        var ratings = scenario.Votes.Ratings();
        Assert.Equal(2, ratings.Count);

        var gratin = Assert.Single(scenario.Votes.Ratings("GRATIN DAUPHINOIS"));
        Assert.Equal(4, gratin.Count);
        Assert.Equal(3.5, gratin.Average);
        Assert.Equal(DishTitles.Key("Gratin dauphinois"), gratin.Key);

        // The latest spelling names it.
        Assert.Equal("Gratín dauphinois", gratin.Title);

        Assert.Equal(1, gratin.ByPerson["G"].Count);
        Assert.Equal(5, gratin.ByPerson["G"].Average);
        Assert.Equal(4, gratin.ByPerson["O"].Average);
        Assert.Equal(2, gratin.ByPerson["A"].Average);
        Assert.False(gratin.ByPerson.ContainsKey("C"));
        Assert.Equal(1, gratin.Anonymous.Count);
        Assert.Equal(3, gratin.Anonymous.Average);
        Assert.Equal(Today, gratin.LastVote);

        Assert.Empty(scenario.Votes.Ratings("Tartiflette"));
    }

    [Fact]
    public async Task A_named_vote_replaces_the_persons_earlier_vote_for_the_dish_across_dates_and_spellings()
    {
        using var scenario = FixtureScenario.Open("empty");

        await VoteAsync(scenario, "Gratin dauphinois", 2, "G", new DateOnly(2026, 12, 1), "dinner", new DateOnly(2026, 12, 1));
        await VoteAsync(scenario, "Chili", 3, "G");

        var second = await VoteAsync(scenario, "gratins  Dauphinois", 5, "g", new DateOnly(2026, 12, 29), "lunch");
        Assert.True(second.Replaced);

        // In the earlier vote's place, with everything new: stars, spelling, meal, slot, day.
        var records = scenario.Votes.Records();
        Assert.Equal(2, records.Count);
        Assert.Equal(new VoteRecord
        {
            Dish = "gratins  Dauphinois",
            Stars = "5",
            By = "G",
            Meal = "2026-12-29",
            Slot = "lunch",
            At = "2026-12-30",
        }, records[0]);
        Assert.Equal("Chili", records[1].Dish);

        var gratin = Assert.Single(scenario.Votes.Ratings("Gratin dauphinois"));
        Assert.Equal(1, gratin.Count);
        Assert.Equal(5, gratin.Average);
        Assert.Equal(1, gratin.ByPerson["G"].Count);
        Assert.Equal(5, gratin.ByPerson["G"].Average);

        // The other dish is the person's own business.
        Assert.Equal(3, scenario.Votes.Ratings("Chili").Single().ByPerson["G"].Average);
    }

    [Fact]
    public async Task Another_person_or_an_anonymous_vote_replaces_nothing()
    {
        using var scenario = FixtureScenario.Open("empty");

        await VoteAsync(scenario, "Tartiflette", 5, "G");
        Assert.False((await VoteAsync(scenario, "Tartiflette", 4, "A")).Replaced);
        Assert.False((await VoteAsync(scenario, "Tartiflette", 1, null)).Replaced);
        Assert.False((await VoteAsync(scenario, "tartiflettes", 2, null)).Replaced);

        // Anonymous votes stay additive: there is nobody to match them to.
        Assert.Equal(4, scenario.Votes.Records().Count);

        var tartiflette = Assert.Single(scenario.Votes.Ratings("Tartiflette"));
        Assert.Equal(4, tartiflette.Count);
        Assert.Equal(3, tartiflette.Average);
        Assert.Equal(5, tartiflette.ByPerson["G"].Average);
        Assert.Equal(4, tartiflette.ByPerson["A"].Average);
        Assert.Equal(2, tartiflette.Anonymous.Count);
        Assert.Equal(1.5, tartiflette.Anonymous.Average);
    }

    [Fact]
    public async Task Several_hand_edited_votes_by_one_person_are_counted_then_all_replaced()
    {
        using var scenario = FixtureScenario.Open("empty");

        Directory.CreateDirectory(scenario.MenuRoot);
        File.WriteAllText(scenario.Paths.VotesFile, """
            votes:
              - dish: Chili
                stars: 2
                by: G
                at: 2026-11-02
              - dish: Chili
                stars: 4
                at: 2026-11-03
              - dish: chili
                stars: 3
                by: g
                at: 2026-11-10
              - dish: Chili
                stars: 9
                by: G
              - dish: Chilis
                stars: 5
                by: G
                at: 2026-11-20
            """);

        // Reading counts what the file has, and rewrites nothing.
        var before = File.ReadAllText(scenario.Paths.VotesFile);
        var chili = Assert.Single(scenario.Votes.Ratings("Chili"));
        Assert.Equal(4, chili.Count);
        Assert.Equal(3, chili.ByPerson["G"].Count);
        Assert.Equal(before, File.ReadAllText(scenario.Paths.VotesFile));

        Assert.True((await VoteAsync(scenario, "Chili", 1, "G")).Replaced);

        var yaml = File.ReadAllText(scenario.Paths.VotesFile).Replace("\r\n", "\n");

        // The first takes the new vote, the others go; the anonymous one and the
        // one that never counted (nine stars) stay as they were.
        Assert.Equal("""
            votes:
              - dish: Chili
                stars: 1
                by: G
                at: 2026-12-30
              - dish: Chili
                stars: 4
                at: 2026-11-03
              - dish: Chili
                stars: 9
                by: G

            """.Replace("\r\n", "\n"), yaml);

        chili = Assert.Single(scenario.Votes.Ratings("Chili"));
        Assert.Equal(2, chili.Count);
        Assert.Equal(2.5, chili.Average);
        Assert.Equal(1, chili.ByPerson["G"].Count);
        Assert.Equal(1, chili.ByPerson["G"].Average);
        Assert.Equal(1, chili.Anonymous.Count);
    }

    [Fact]
    public async Task The_file_holds_the_vote_and_nothing_about_the_device()
    {
        using var scenario = FixtureScenario.Open("empty");

        await scenario.Votes.AddAsync(
            scenario.Votes.Validate(new NewVote
            {
                Title = "Saumon poêlé, brocoli vapeur, quinoa",
                Stars = 4,
                By = "G",
                Date = new DateOnly(2026, 12, 29),
                Slot = "lunch",
            }).Vote!,
            Today);

        await VoteAsync(scenario, "Chili", 2, null);

        var yaml = File.ReadAllText(scenario.Paths.VotesFile).Replace("\r\n", "\n");

        Assert.Equal("""
            votes:
              - dish: Saumon poêlé, brocoli vapeur, quinoa
                stars: 4
                by: G
                meal: 2026-12-29
                slot: lunch
                at: 2026-12-30
              - dish: Chili
                stars: 2
                at: 2026-12-30

            """.Replace("\r\n", "\n"), yaml);
    }

    [Fact]
    public async Task A_hand_edited_vote_that_makes_no_sense_is_reported_not_counted_and_kept()
    {
        using var scenario = FixtureScenario.Open("empty");

        Directory.CreateDirectory(scenario.MenuRoot);
        File.WriteAllText(scenario.Paths.VotesFile, """
            votes:
              - dish: Chili
                stars: 7
              - dish: Chili
                stars: "3"
                at: hier
              - stars: 4
            """);

        var chili = Assert.Single(scenario.Votes.Ratings());
        Assert.Equal(1, chili.Count);
        Assert.Equal(3, chili.Average);
        Assert.Equal(3, scenario.Votes.Issues().Count);

        // A new vote is added without losing what could not be counted.
        await VoteAsync(scenario, "Chili", 5, null);

        Assert.Equal(4, scenario.Votes.Records().Count);
        Assert.Equal("7", scenario.Votes.Records()[0].Stars);
        Assert.Equal(2, scenario.Votes.Ratings().Single().Count);
    }

    [Fact]
    public async Task A_file_that_does_not_read_is_never_overwritten()
    {
        using var scenario = FixtureScenario.Open("empty");

        Directory.CreateDirectory(scenario.MenuRoot);
        const string broken = "votes: [unclosed\n";
        File.WriteAllText(scenario.Paths.VotesFile, broken);

        var result = await scenario.Votes.AddAsync(new NewVote { Title = "Chili", Stars = 4 }, Today);

        Assert.False(result.Success);
        Assert.Equal(broken, File.ReadAllText(scenario.Paths.VotesFile));
        Assert.NotEmpty(scenario.Votes.Issues());
        Assert.Empty(scenario.Votes.Ratings());
    }

    [Fact]
    public void The_basic_fixture_votes_read_cleanly()
    {
        using var scenario = FixtureScenario.Open("basic");

        Assert.Empty(scenario.Votes.Issues());

        var tartiflette = Assert.Single(scenario.Votes.Ratings("Tartiflette"));
        Assert.Equal(2, tartiflette.Count);
        Assert.Equal(1, tartiflette.Anonymous.Count);
    }

    [Fact]
    public async Task Removing_a_named_vote_takes_that_persons_votes_for_the_dish_and_nothing_else()
    {
        using var scenario = FixtureScenario.Open("empty");

        await VoteAsync(scenario, "Chili", 2, "G", today: new DateOnly(2026, 12, 1));
        await VoteAsync(scenario, "Chili", 4, "A");
        await VoteAsync(scenario, "Chili", 3, null);
        await VoteAsync(scenario, "Gratin", 5, "G");

        // A further one by G left by hand-editing goes too; one that never counted stays.
        File.AppendAllText(scenario.Paths.VotesFile, "  - dish: chili\n    stars: 5\n    by: g\n  - dish: Chili\n    stars: 9\n    by: G\n");

        var result = await scenario.Votes.RemoveNamedAsync("CHILI", "G");

        Assert.True(result.Success);
        Assert.Equal(2, result.Removed);

        var chili = Assert.Single(scenario.Votes.Ratings("Chili"));
        Assert.Equal(2, chili.Count);
        Assert.False(chili.ByPerson.ContainsKey("G"));
        Assert.Equal(1, chili.ByPerson["A"].Count);
        Assert.Equal(1, chili.Anonymous.Count);
        Assert.Single(scenario.Votes.Ratings("Gratin"));
        Assert.Contains(scenario.Votes.Records(), r => r.Stars == "9");

        // Nothing left to remove: said, not an error.
        Assert.Equal(0, (await scenario.Votes.RemoveNamedAsync("Chili", "G")).Removed);
    }

    [Fact]
    public async Task Anonymous_votes_are_listed_with_their_ordinal_and_removed_only_when_the_guard_still_matches()
    {
        using var scenario = FixtureScenario.Open("empty");

        await VoteAsync(scenario, "Chili", 4, "G");
        await VoteAsync(scenario, "Chili", 2, null, meal: new DateOnly(2026, 12, 11), slot: "lunch", today: new DateOnly(2026, 12, 12));
        await VoteAsync(scenario, "Gratin", 5, null);
        await VoteAsync(scenario, "chilis", 5, null);

        var listed = scenario.Votes.AnonymousVotes("Chili");

        Assert.Equal([1, 3], listed.Select(v => v.Ordinal));
        Assert.Equal(2, listed[0].Stars);
        Assert.Equal(new DateOnly(2026, 12, 12), listed[0].At);
        Assert.Equal(new DateOnly(2026, 12, 11), listed[0].Meal);
        Assert.Equal("lunch", listed[0].Slot);

        // A stale guard -- wrong stars, wrong day, another dish, a named vote's
        // place, past the end -- removes nothing.
        Assert.Equal(0, (await scenario.Votes.RemoveAnonymousAsync(1, "Chili", 3, new DateOnly(2026, 12, 12))).Removed);
        Assert.Equal(0, (await scenario.Votes.RemoveAnonymousAsync(1, "Chili", 2, Today)).Removed);
        Assert.Equal(0, (await scenario.Votes.RemoveAnonymousAsync(1, "Gratin", 2, new DateOnly(2026, 12, 12))).Removed);
        Assert.Equal(0, (await scenario.Votes.RemoveAnonymousAsync(0, "Chili", 4, Today)).Removed);
        Assert.Equal(0, (await scenario.Votes.RemoveAnonymousAsync(9, "Chili", 2, Today)).Removed);
        Assert.Equal(4, scenario.Votes.Records().Count);

        var removed = await scenario.Votes.RemoveAnonymousAsync(1, "chili", 2, new DateOnly(2026, 12, 12));
        Assert.Equal(1, removed.Removed);

        // The file moved up: the old ordinal 3 is now 2, and the old address is stale.
        Assert.Equal([2], scenario.Votes.AnonymousVotes("Chili").Select(v => v.Ordinal));
        Assert.Equal(0, (await scenario.Votes.RemoveAnonymousAsync(3, "Chili", 5, Today)).Removed);
        Assert.Equal(1, (await scenario.Votes.RemoveAnonymousAsync(2, "Chili", 5, Today)).Removed);

        var chili = Assert.Single(scenario.Votes.Ratings("Chili"));
        Assert.Equal(1, chili.Count);
        Assert.Equal(1, chili.ByPerson["G"].Count);
    }

    private static async Task<VoteWriteResult> VoteAsync(
        FixtureScenario scenario,
        string title,
        int stars,
        string? by,
        DateOnly? meal = null,
        string? slot = null,
        DateOnly? today = null)
    {
        var (vote, error) = scenario.Votes.Validate(new NewVote { Title = title, Stars = stars, By = by, Date = meal, Slot = slot });
        Assert.True(vote is not null, error);

        var result = await scenario.Votes.AddAsync(vote!, today ?? Today);
        Assert.True(result.Success, result.Error);

        return result;
    }
}
