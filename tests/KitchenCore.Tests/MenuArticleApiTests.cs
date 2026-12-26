using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using KitchenCore.Core.Config;
using KitchenCore.Server;
using KitchenCore.Shared;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.DependencyInjection;

namespace KitchenCore.Tests;

/// <summary>
/// The menu articles over HTTP, as the menu-planning script and the shopping
/// page see them: the <c>list</c> field's name and values, what PUT accepts, and
/// the shapes of the two menu-articles routes. A real server on loopback, over
/// a copy of a fixture, with an approved editor device.
/// </summary>
public sealed class MenuArticleApiTests : IAsyncLifetime
{
    // A Saturday; the delivery of the week of the 21st is on Thursday the 24th.
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    private FixtureScenario _scenario = null!;
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async Task InitializeAsync()
    {
        _scenario = FixtureScenario.Open("empty");

        var devices = new DeviceStore(_scenario.Paths, _scenario.Config);
        var granted = await devices.RegisterAsync(new AccessRequest { Name = "Api-" + Guid.NewGuid().ToString("N")[..8] });
        var id = devices.List().Single(d => d.Name == granted.Identity.Name).Id;
        await devices.UpdateAsync(id, new DeviceUpdate
        {
            Approved = true,
            Sections = new() { ["menu"] = SectionRole.Editor, ["shopping"] = SectionRole.Editor },
        });

        // The server's manifest, as the desktop app passes it: otherwise
        // MapStaticAssets looks for one named after the test host.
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
    public async Task An_articles_list_goes_in_through_put_and_comes_out_of_both_routes()
    {
        var put = await _http.PutAsJsonAsync("/api/menu/entry", new
        {
            date = "2026-12-28",
            slot = "dinner",
            entry = new
            {
                title = "Choucroute",
                articles = new object[]
                {
                    new { title = "Choucroute garnie 1 kg", url = "https://example.com/choucroute", quantity = "1" },
                    new { title = "Riesling 75 cl", quantity = "2", list = "Delhaize" },
                    new { title = "Moutarde", list = "auchan" },
                },
            },
        });
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);

        // Stored as config spells it; the weekly list not at all.
        var file = _scenario.ReadMenuFile(Path.Combine("2026", "2026-12.yaml")).Replace("\r\n", "\n");
        Assert.Contains("        - title: Riesling 75 cl\n          quantity: \"2\"\n          list: delhaize\n", file);
        Assert.Equal(2, file.Split("list:").Length);

        // The menu itself: the stored value, null for the weekly list.
        var range = await _http.GetFromJsonAsync<JsonElement>("/api/menu/range?from=2026-12-28&to=2026-12-28");
        var articles = range.GetProperty("days")[0].GetProperty("cells").EnumerateArray()
            .Single(c => c.GetProperty("slot").GetString() == "dinner")
            .GetProperty("entries")[0].GetProperty("articles");
        Assert.Equal("delhaize", articles[1].GetProperty("list").GetString());
        Assert.Equal(JsonValueKind.Null, articles[2].GetProperty("list").ValueKind);

        // The weekly list's tab: its own articles only, each with its list resolved.
        // Monday the 28th is bought by the week of the 21st, delivered on Thursday the 24th.
        var weekly = await _http.GetFromJsonAsync<JsonElement>("/api/shopping/sessions/2026-12-21/menu-articles");
        Assert.Equal("2026-12-21", weekly.GetProperty("week").GetString());
        Assert.Equal("auchan", weekly.GetProperty("list").GetString());
        Assert.True(DateOnly.Parse(weekly.GetProperty("coversFrom").GetString()!) <= new DateOnly(2026, 12, 28));
        Assert.True(DateOnly.Parse(weekly.GetProperty("coversTo").GetString()!) >= new DateOnly(2026, 12, 28));
        var weeklyMeal = weekly.GetProperty("meals").EnumerateArray().Single(m => m.GetProperty("title").GetString() == "Choucroute");
        Assert.Equal(
            ["Choucroute garnie 1 kg", "Moutarde"],
            weeklyMeal.GetProperty("articles").EnumerateArray().Select(a => a.GetProperty("title").GetString()));
        Assert.All(weeklyMeal.GetProperty("articles").EnumerateArray(), a => Assert.Equal("auchan", a.GetProperty("list").GetString()));

        // Delhaize's tab: the next 14 days from today, the same meal with its share.
        var delhaize = await _http.GetFromJsonAsync<JsonElement>("/api/shopping/lists/delhaize/menu-articles");
        Assert.Equal("delhaize", delhaize.GetProperty("list").GetString());
        Assert.Equal("2026-12-26", delhaize.GetProperty("from").GetString());
        Assert.Equal("2027-01-08", delhaize.GetProperty("to").GetString());
        var meal = Assert.Single(delhaize.GetProperty("meals").EnumerateArray());
        Assert.Equal("2026-12-28", meal.GetProperty("date").GetString());
        Assert.Equal("dinner", meal.GetProperty("slot").GetString());
        Assert.Equal(0, meal.GetProperty("entryIndex").GetInt32());
        Assert.False(meal.GetProperty("inCart").GetBoolean());
        var wine = Assert.Single(meal.GetProperty("articles").EnumerateArray());
        Assert.Equal("Riesling 75 cl", wine.GetProperty("title").GetString());
        Assert.Equal("2", wine.GetProperty("quantity").GetString());
        Assert.Equal("delhaize", wine.GetProperty("list").GetString());

        // The tick from that tab is the meal's own inCart.
        var tick = await _http.PostAsJsonAsync("/api/shopping/lists/delhaize/menu-articles/in-cart", new
        {
            date = "2026-12-28",
            slot = "dinner",
            entryIndex = 0,
            title = "Choucroute",
            inCart = true,
        });
        Assert.Equal(HttpStatusCode.OK, tick.StatusCode);
        var ticked = await tick.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(ticked.GetProperty("meals")[0].GetProperty("inCart").GetBoolean());
        Assert.Contains("inCart: true", _scenario.ReadMenuFile(Path.Combine("2026", "2026-12.yaml")));
    }

    [Fact]
    public async Task A_list_config_does_not_have_is_refused_by_put()
    {
        var put = await _http.PutAsJsonAsync("/api/menu/entry", new
        {
            date = "2026-12-29",
            slot = "dinner",
            entry = new { title = "Raclette", articles = new[] { new { title = "Fromage", list = "carrefour" } } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, put.StatusCode);
        Assert.Contains("delhaize", await put.Content.ReadAsStringAsync());
        Assert.False(File.Exists(Path.Combine(_scenario.MenuRoot, "2026", "2026-12.yaml")) &&
                     _scenario.ReadMenuFile(Path.Combine("2026", "2026-12.yaml")).Contains("Raclette"));
    }

    [Fact]
    public async Task Only_ad_hoc_lists_have_the_list_route()
    {
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/shopping/lists/auchan/menu-articles")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await _http.GetAsync("/api/shopping/lists/nowhere/menu-articles")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _http.GetAsync("/api/shopping/lists/others/menu-articles")).StatusCode);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
