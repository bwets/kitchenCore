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
/// The device's person and the vote removals over HTTP: who may remove which
/// vote, the self-set-once rule, and the shapes the votes page and the Admin
/// page read. A real server on loopback, over a copy of a fixture, with one
/// device per role: G's phone, a shared (anonymous) tablet, an admin, and a
/// device that has not said who uses it.
/// </summary>
public sealed class VoteApiTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);

    private FixtureScenario _scenario = null!;
    private WebApplication _app = null!;
    private string _address = null!;
    private DeviceStore _devices = null!;

    private HttpClient _phone = null!;
    private HttpClient _tablet = null!;
    private HttpClient _admin = null!;
    private HttpClient _fresh = null!;
    private string _freshId = null!;

    public async Task InitializeAsync()
    {
        _scenario = FixtureScenario.Open("empty");
        _devices = new DeviceStore(_scenario.Paths, _scenario.Config);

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

        _address = _app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();

        (_phone, _) = await DeviceAsync("G");
        (_tablet, _) = await DeviceAsync(DevicePersons.Anonymous);
        (_admin, _) = await DeviceAsync(null, admin: true);
        (_fresh, _freshId) = await DeviceAsync(null);
    }

    public async Task DisposeAsync()
    {
        foreach (var http in new[] { _phone, _tablet, _admin, _fresh })
        {
            http.Dispose();
        }

        await _app.StopAsync();
        await _app.DisposeAsync();
        _scenario.Dispose();
    }

    [Fact]
    public async Task The_identity_carries_the_person_and_a_device_says_its_own_only_once()
    {
        var me = await _phone.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("G", me.GetProperty("identity").GetProperty("person").GetString());

        var tablet = await _tablet.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("anonymous", tablet.GetProperty("identity").GetProperty("person").GetString());

        var fresh = await _fresh.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal(JsonValueKind.Null, fresh.GetProperty("identity").GetProperty("person").ValueKind);

        Assert.Equal(HttpStatusCode.BadRequest, (await _fresh.PutAsJsonAsync("/api/auth/me/person", new { person = "Zed" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _fresh.PutAsJsonAsync("/api/auth/me/person", new { person = "o" })).StatusCode);

        fresh = await _fresh.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("O", fresh.GetProperty("identity").GetProperty("person").GetString());

        // Set once; changing it is the admin's.
        Assert.Equal(HttpStatusCode.Conflict, (await _fresh.PutAsJsonAsync("/api/auth/me/person", new { person = "G" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _phone.PutAsJsonAsync("/api/auth/me/person", new { person = "A" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await _tablet.PutAsJsonAsync("/api/auth/me/person", new { person = "A" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _admin.PatchAsJsonAsync($"/api/admin/devices/{_freshId}", new { person = "C" })).StatusCode);
        fresh = await _fresh.GetFromJsonAsync<JsonElement>("/api/auth/me");
        Assert.Equal("C", fresh.GetProperty("identity").GetProperty("person").GetString());
    }

    [Fact]
    public async Task The_admin_page_lists_and_sets_the_person_and_refuses_one_that_is_not()
    {
        Assert.Equal(HttpStatusCode.BadRequest, (await _admin.PatchAsJsonAsync($"/api/admin/devices/{_freshId}", new { person = "Zed" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await _admin.PatchAsJsonAsync($"/api/admin/devices/{_freshId}", new { person = "anonymous" })).StatusCode);

        var list = await _admin.GetFromJsonAsync<JsonElement>("/api/admin/devices");
        var fresh = list.EnumerateArray().Single(d => d.GetProperty("id").GetString() == _freshId);
        Assert.Equal("anonymous", fresh.GetProperty("person").GetString());

        // Not an admin: no setting anyone's person, its own included.
        Assert.Equal(HttpStatusCode.Forbidden, (await _phone.PatchAsJsonAsync($"/api/admin/devices/{_freshId}", new { person = "G" })).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await _admin.PatchAsJsonAsync($"/api/admin/devices/{_freshId}", new { person = "" })).StatusCode);
        list = await _admin.GetFromJsonAsync<JsonElement>("/api/admin/devices");
        fresh = list.EnumerateArray().Single(d => d.GetProperty("id").GetString() == _freshId);
        Assert.Equal(JsonValueKind.Null, fresh.GetProperty("person").ValueKind);
    }

    [Fact]
    public async Task Only_the_persons_own_device_or_an_admin_removes_a_named_vote()
    {
        await VoteAsync(_phone, "Chili", 2, "G");
        await VoteAsync(_tablet, "Chili", 4, "A");
        await VoteAsync(_tablet, "Chili", 3, null);

        // The shared tablet may vote as G, but never take G's vote back; nor may another person's device.
        Assert.Equal(HttpStatusCode.Forbidden, (await _tablet.DeleteAsync("/api/menu/votes?title=Chili&by=G")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _phone.DeleteAsync("/api/menu/votes?title=Chili&by=A")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await _phone.DeleteAsync("/api/menu/votes?title=Chili&by=anonymous")).StatusCode);

        var removed = await _phone.DeleteAsync("/api/menu/votes?title=chilis&by=g");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);

        var rating = await removed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(
            ["title", "key", "count", "average", "byPerson", "anonymous", "lastVote"],
            rating.EnumerateObject().Select(p => p.Name));
        Assert.Equal(2, rating.GetProperty("count").GetInt32());
        Assert.False(rating.GetProperty("byPerson").TryGetProperty("G", out _));

        // Nothing left of G's to remove.
        Assert.Equal(HttpStatusCode.NotFound, (await _phone.DeleteAsync("/api/menu/votes?title=Chili&by=G")).StatusCode);

        // An admin may remove anyone's; the last vote gone, the rating is all zeros.
        Assert.Equal(HttpStatusCode.OK, (await _admin.DeleteAsync("/api/menu/votes?title=Chili&by=A")).StatusCode);
        Assert.Equal(1, _scenario.Votes.Ratings("Chili").Single().Count);

        await VoteAsync(_phone, "Gratin", 5, "G");
        var last = await (await _phone.DeleteAsync("/api/menu/votes?title=Gratin&by=G")).Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(0, last.GetProperty("count").GetInt32());
        Assert.Equal(DishTitles.Key("Gratin"), last.GetProperty("key").GetString());
    }

    [Fact]
    public async Task Anonymous_votes_are_listed_and_removed_by_an_admin_only_by_ordinal_and_guard()
    {
        await VoteAsync(_phone, "Chili", 5, "G");
        await VoteAsync(_tablet, "Chili", 2, null, new DateOnly(2026, 12, 11), "lunch");
        await VoteAsync(_tablet, "Chili", 4, null);

        Assert.Equal(HttpStatusCode.Forbidden, (await _phone.GetAsync("/api/menu/votes/anonymous?title=Chili")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await _tablet.GetAsync("/api/menu/votes/anonymous?title=Chili")).StatusCode);

        var listed = await _admin.GetFromJsonAsync<JsonElement>("/api/menu/votes/anonymous?title=chili");
        var first = listed.EnumerateArray().First();
        Assert.Equal(2, listed.GetArrayLength());
        Assert.Equal(["ordinal", "stars", "at", "meal", "slot"], first.EnumerateObject().Select(p => p.Name));
        Assert.Equal(1, first.GetProperty("ordinal").GetInt32());
        Assert.Equal(2, first.GetProperty("stars").GetInt32());
        Assert.Equal("2026-12-26", first.GetProperty("at").GetString());
        Assert.Equal("2026-12-11", first.GetProperty("meal").GetString());
        Assert.Equal("lunch", first.GetProperty("slot").GetString());

        // Not an admin: refused even with the right guard.
        Assert.Equal(HttpStatusCode.Forbidden,
            (await _phone.DeleteAsync("/api/menu/votes/anonymous/1?title=Chili&stars=2&at=2026-12-26")).StatusCode);

        // A stale guard removes nothing: wrong stars, wrong day, or a named vote's place.
        Assert.Equal(HttpStatusCode.NotFound,
            (await _admin.DeleteAsync("/api/menu/votes/anonymous/1?title=Chili&stars=4&at=2026-12-26")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _admin.DeleteAsync("/api/menu/votes/anonymous/1?title=Chili&stars=2&at=2026-12-25")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound,
            (await _admin.DeleteAsync("/api/menu/votes/anonymous/0?title=Chili&stars=5&at=2026-12-26")).StatusCode);
        Assert.Equal(3, _scenario.Votes.Ratings("Chili").Single().Count);

        var removed = await _admin.DeleteAsync("/api/menu/votes/anonymous/1?title=Chili&stars=2&at=2026-12-26");
        Assert.Equal(HttpStatusCode.OK, removed.StatusCode);

        var rating = await removed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(2, rating.GetProperty("count").GetInt32());
        Assert.Equal(1, rating.GetProperty("anonymous").GetProperty("count").GetInt32());

        // The one after it moved up a place.
        listed = await _admin.GetFromJsonAsync<JsonElement>("/api/menu/votes/anonymous?title=Chili");
        Assert.Equal(1, listed.EnumerateArray().Single().GetProperty("ordinal").GetInt32());
    }

    /// <summary>An approved menu viewer, with the given person (and admin) set by an admin.</summary>
    private async Task<(HttpClient Http, string Id)> DeviceAsync(string? person, bool admin = false)
    {
        var granted = await _devices.RegisterAsync(new AccessRequest { Name = "Votes-" + Guid.NewGuid().ToString("N")[..8] });
        var id = _devices.List().Single(d => d.Name == granted.Identity.Name).Id;

        await _devices.UpdateAsync(id, new DeviceUpdate
        {
            Approved = true,
            Admin = admin,
            Sections = new() { ["menu"] = SectionRole.Viewer },
            Person = person,
        });

        var http = new HttpClient { BaseAddress = new Uri(_address) };
        http.DefaultRequestHeaders.Add("X-Device-Token", granted.Token);
        return (http, id);
    }

    private static async Task VoteAsync(HttpClient http, string title, int stars, string? by, DateOnly? date = null, string? slot = null)
    {
        var response = await http.PostAsJsonAsync("/api/menu/votes", new NewVote { Title = title, Stars = stars, By = by, Date = date, Slot = slot });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private sealed class FixedTime(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;

        public override TimeZoneInfo LocalTimeZone => TimeZoneInfo.Utc;
    }
}
