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
        await VoteAsync(scenario, "gratin  Dauphinois", 4, "G");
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

        Assert.Equal(2, gratin.ByPerson["G"].Count);
        Assert.Equal(4.5, gratin.ByPerson["G"].Average);
        Assert.Equal(2, gratin.ByPerson["A"].Average);
        Assert.False(gratin.ByPerson.ContainsKey("O"));
        Assert.Equal(1, gratin.Anonymous.Count);
        Assert.Equal(3, gratin.Anonymous.Average);
        Assert.Equal(Today, gratin.LastVote);

        Assert.Empty(scenario.Votes.Ratings("Tartiflette"));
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

    private static async Task VoteAsync(FixtureScenario scenario, string title, int stars, string? by)
    {
        var (vote, error) = scenario.Votes.Validate(new NewVote { Title = title, Stars = stars, By = by });
        Assert.True(vote is not null, error);

        var result = await scenario.Votes.AddAsync(vote!, Today);
        Assert.True(result.Success, result.Error);
    }
}
