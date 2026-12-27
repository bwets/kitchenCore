using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KitchenCore.Core.Config;
using KitchenCore.Core.Menu;
using KitchenCore.Server;
using KitchenCore.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace KitchenCore.Tests;

/// <summary>
/// The lunch votes page: which dishes it lists, the order it shows them in for
/// one person, and the shape of GET /api/menu/votes/lunch-dishes.
/// </summary>
public class LunchDishesTests
{
    private static readonly DateOnly Today = new(2026, 12, 26);

    /// <summary>A year of lunches and dinners, with the placeholders a family really writes.</summary>
    internal static void WriteHistory(FixtureScenario scenario)
    {
        Directory.CreateDirectory(Path.Combine(scenario.MenuRoot, "2026"));
        Directory.CreateDirectory(Path.Combine(scenario.MenuRoot, "2025"));

        File.WriteAllText(Path.Combine(scenario.MenuRoot, "2026", "2026-12.yaml"), """
            year: 2026
            days:
              2026-12-01:
                lunch:
                  title: Gratin dauphinois
                dinner:
                  title: Soupe
              2026-12-02:
                lunch:
                  title: Restes / Tartines
              2026-12-03:
                lunch:
                  title: WOLT
              2026-12-04:
                lunch:
                  title: "?"
              2026-12-07:
                lunch:
                  title: Pizza
                  eatingOut: true
              2026-12-08:
                lunch:
                  title: gratins  Dauphinois
              2026-12-09:
                lunch:
                  title: Restes
              2026-12-10:
                lunch:
                  title: Tartines
              2026-12-11:
                lunch:
                  title: Chili
              2026-12-30:
                lunch:
                  title: Tartiflette
            """);

        File.WriteAllText(Path.Combine(scenario.MenuRoot, "2025", "2025-05.yaml"), """
            year: 2025
            days:
              2025-05-05:
                lunch:
                  title: Lasagnes
              2025-05-06:
                lunch:
                  title: Quiche lorraine
            """);
    }

    [Fact]
    public async Task Only_lunch_dishes_grouped_loosely_without_placeholders_or_meals_out()
    {
        using var scenario = FixtureScenario.Open("empty");
        WriteHistory(scenario);

        // An old lunch with a vote stays; one without falls out of the year.
        await VoteAsync(scenario, "Lasagne", 4, "G", "lunch");

        // A dish voted from a lunch no meal on file carries any more.
        await VoteAsync(scenario, "Couscous", 5, "A", "lunch");

        // Voted from a dinner, never served at lunch: not a lunch dish.
        await VoteAsync(scenario, "Soupe", 3, "G", "dinner");

        var dishes = new LunchDishesView(scenario.Store, scenario.Votes).List(Today);

        Assert.Equal(["Chili", "Couscous", "gratins  Dauphinois", "Lasagnes"], dishes.Select(d => d.Title));

        var gratin = dishes.Single(d => d.Key == DishTitles.Key("Gratin dauphinois"));
        Assert.Equal(2, gratin.TimesServed);
        Assert.Equal(new DateOnly(2026, 12, 8), gratin.LastServed);
        Assert.Equal(0, gratin.Count);
        Assert.Empty(gratin.ByPerson);

        var lasagnes = dishes.Single(d => d.Title == "Lasagnes");
        Assert.Equal(1, lasagnes.TimesServed);
        Assert.Equal(new DateOnly(2025, 5, 5), lasagnes.LastServed);
        Assert.Equal(1, lasagnes.Count);
        Assert.Equal(4, lasagnes.ByPerson["G"].Average);

        var couscous = dishes.Single(d => d.Title == "Couscous");
        Assert.Equal(0, couscous.TimesServed);
        Assert.Null(couscous.LastServed);
        Assert.Equal(5, couscous.Average);
    }

    [Theory]
    [InlineData("Restes", true)]
    [InlineData("restes / tartines", true)]
    [InlineData("Restes + Tartines", true)]
    [InlineData("Tartines", true)]
    [InlineData("WOLT", true)]
    [InlineData("?", true)]
    [InlineData("  ", true)]
    [InlineData(null, true)]
    [InlineData("Restes de gratin", false)]
    [InlineData("Tartiflette", false)]
    [InlineData("Saumon poêlé, brocoli vapeur, quinoa", false)]
    public void Placeholders_are_not_dishes(string? title, bool placeholder) =>
        Assert.Equal(placeholder, DishTitles.IsPlaceholder(title));

    private static LunchDish Dish(string title, double average, int served, params (string Person, double Stars)[] by) => new()
    {
        Title = title,
        Key = DishTitles.Key(title),
        TimesServed = served,
        Average = average,
        Count = average == 0 ? 0 : by.Length + 1,
        ByPerson = by.ToDictionary(b => b.Person, b => new VoteTally { Count = 1, Average = b.Stars }),
    };

    private static readonly LunchDish[] Sample =
    [
        Dish("Chou-fleur", 2, 3, ("G", 1)),
        Dish("Chili", 4, 2, ("G", 3)),
        Dish("Lasagnes", 4.5, 1),
        Dish("Quiche", 3, 9),
        Dish("Gratin", 4, 6, ("G", 5), ("A", 1)),
        Dish("Endives", 3, 1, ("G", 3)),
        Dish("Pâtes", 3, 4),
        Dish("Tartiflette", 4, 2, ("G", 4)),
        Dish("Soupe", 0, 1),
    ];

    [Fact]
    public void Descending_is_the_persons_best_first_ties_by_average_then_served_and_the_unrated_last()
    {
        // G: 5, 4, then the two 3s (Chili's average is higher), 1 -- then the
        // unrated by average, then most served, the never voted last.
        Assert.Equal(
            ["Gratin", "Tartiflette", "Chili", "Endives", "Chou-fleur", "Lasagnes", "Quiche", "Pâtes", "Soupe"],
            LunchDishOrder.For(Sample, "G").Select(d => d.Title));

        // A rated only the gratin; the key is matched without case.
        Assert.Equal("Gratin", LunchDishOrder.For(Sample, "a")[0].Title);
        Assert.Equal(1, LunchDishOrder.StarsOf(Sample[4], "a"));
        Assert.Null(LunchDishOrder.StarsOf(Sample[2], "G"));
    }

    [Fact]
    public void Ascending_is_the_persons_worst_first_and_the_unrated_still_come_after_in_the_same_order()
    {
        Assert.Equal(
            ["Chou-fleur", "Endives", "Chili", "Tartiflette", "Gratin", "Lasagnes", "Quiche", "Pâtes", "Soupe"],
            LunchDishOrder.For(Sample, "G", ascending: true).Select(d => d.Title));
    }

    [Fact]
    public void The_filter_is_relative_to_the_persons_own_votes()
    {
        Assert.Equal(
            ["Gratin", "Tartiflette", "Chili", "Endives", "Chou-fleur"],
            LunchDishOrder.For(Sample, "G", LunchDishFilter.Rated).Select(d => d.Title));

        Assert.Equal(
            ["Lasagnes", "Quiche", "Pâtes", "Soupe"],
            LunchDishOrder.For(Sample, "G", LunchDishFilter.NotRated).Select(d => d.Title));

        Assert.Equal(
            ["Lasagnes", "Chili", "Tartiflette", "Quiche", "Pâtes", "Endives", "Chou-fleur", "Soupe"],
            LunchDishOrder.For(Sample, "A", LunchDishFilter.NotRated).Select(d => d.Title));

        Assert.Equal(Sample.Length, LunchDishOrder.For(Sample, "G", LunchDishFilter.All).Count);
    }

    [Fact]
    public void Anonymously_the_overall_average_ranks_and_the_filter_does_not_apply()
    {
        // Ties by times served; the dish nobody voted for is "not rated", so last.
        Assert.Equal(
            ["Lasagnes", "Gratin", "Chili", "Tartiflette", "Quiche", "Pâtes", "Endives", "Chou-fleur", "Soupe"],
            LunchDishOrder.For(Sample, null, LunchDishFilter.Rated).Select(d => d.Title));

        Assert.Equal(
            ["Chou-fleur", "Endives", "Pâtes", "Quiche", "Chili", "Tartiflette", "Gratin", "Lasagnes", "Soupe"],
            LunchDishOrder.For(Sample, null, LunchDishFilter.NotRated, ascending: true).Select(d => d.Title));
    }

    private static async Task VoteAsync(FixtureScenario scenario, string title, int stars, string by, string slot)
    {
        var (vote, error) = scenario.Votes.Validate(new NewVote { Title = title, Stars = stars, By = by, Slot = slot });
        Assert.True(vote is not null, error);
        Assert.True((await scenario.Votes.AddAsync(vote!, Today)).Success);
    }
}

/// <summary>
/// GET /api/menu/votes/lunch-dishes over HTTP, from a viewer device: the field
/// names the page reads, and that a vote from the page shows up in it.
/// </summary>
public sealed class LunchDishesApiTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    private FixtureScenario _scenario = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _scenario = FixtureScenario.Open("empty");
        LunchDishesTests.WriteHistory(_scenario);

        var devices = new DeviceStore(_scenario.Paths, _scenario.Config);
        var granted = await devices.RegisterAsync(new AccessRequest { Name = "Votes-" + Guid.NewGuid().ToString("N")[..8] });
        var id = devices.List().Single(d => d.Name == granted.Identity.Name).Id;
        await devices.UpdateAsync(id, new DeviceUpdate
        {
            Approved = true,
            Sections = new() { ["menu"] = SectionRole.Viewer },
        });

        _app = KitchenCoreHost.Build(
            [],
            builder =>
            {
                builder.Services.AddSingleton(_scenario.Paths);
                builder.Services.AddSingleton<TimeProvider>(new FixedTime(Now));
            },
            Path.Combine(AppContext.BaseDirectory, "KitchenCore.Server.staticwebassets.endpoints.json"));
        _app.Urls.Add("http://127.0.0.1:0");
        await _app.StartAsync();

        var address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        _http = new HttpClient { BaseAddress = new Uri(address) };
        _http.DefaultRequestHeaders.Add("X-Device-Token", granted.Token);
    }

    public async Task DisposeAsync()
    {
        _http.Dispose();
        await _app.StopAsync();
        await _app.DisposeAsync();
        _scenario.Dispose();
    }

    [Fact]
    public async Task A_viewer_lists_the_lunch_dishes_and_a_named_vote_replaces_their_rating()
    {
        var first = await _http.PostAsJsonAsync("/api/menu/votes", new { title = "Chili", stars = 2, by = "G", slot = "lunch" });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);

        var second = await _http.PostAsJsonAsync("/api/menu/votes", new { title = "chili", stars = 5, by = "G", slot = "lunch" });
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);

        var dishes = await _http.GetFromJsonAsync<JsonElement>("/api/menu/votes/lunch-dishes");
        Assert.Equal(JsonValueKind.Array, dishes.ValueKind);

        var chili = dishes.EnumerateArray().Single(d => d.GetProperty("title").GetString() == "Chili");
        Assert.Equal(
            ["title", "key", "timesServed", "lastServed", "average", "count", "byPerson", "anonymous"],
            chili.EnumerateObject().Select(p => p.Name));
        Assert.Equal(DishTitles.Key("Chili"), chili.GetProperty("key").GetString());
        Assert.Equal(1, chili.GetProperty("timesServed").GetInt32());
        Assert.Equal("2026-12-11", chili.GetProperty("lastServed").GetString());
        Assert.Equal(1, chili.GetProperty("count").GetInt32());
        Assert.Equal(5, chili.GetProperty("average").GetDouble());
        Assert.Equal(1, chili.GetProperty("byPerson").GetProperty("G").GetProperty("count").GetInt32());
        Assert.Equal(5, chili.GetProperty("byPerson").GetProperty("G").GetProperty("average").GetDouble());

        // The lunch still to come is not served yet; the old one without votes is past the year.
        Assert.DoesNotContain(dishes.EnumerateArray(), d => d.GetProperty("title").GetString() is "Tartiflette" or "Quiche lorraine");
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
