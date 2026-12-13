using KitchenCore.Core.Menu;
using KitchenCore.Shared;

namespace KitchenCore.Tests;

/// <summary>
/// The shard index and the store, driven off temp copies of the fixture
/// scenarios so the same corpus backs both manual runs and CI.
/// </summary>
public class MenuStoreTests
{
    [Fact]
    public void Merges_several_shards_of_one_year()
    {
        using var scenario = FixtureScenario.Open("sharded");

        var index = MenuShardIndex.Load(scenario.MenuRoot, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));

        Assert.Empty(index.Issues);
        Assert.Equal(2, index.Files.Count);

        // A date from each shard, reachable through one index.
        Assert.Equal("Soupe aux poireaux", index.Day(new DateOnly(2026, 1, 5))!.ForSlot("lunch").Single().Entry.Title);
        Assert.Equal("Pot-au-feu", index.Day(new DateOnly(2026, 11, 4))!.ForSlot("dinner").Single().Entry.Title);
    }

    [Fact]
    public void Edits_go_back_to_the_shard_the_date_came_from()
    {
        using var scenario = FixtureScenario.Open("sharded");

        var index = MenuShardIndex.Load(scenario.MenuRoot, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));

        Assert.EndsWith("2026.yaml", index.TargetFileFor(new DateOnly(2026, 1, 5), scenario.MenuRoot));
        Assert.EndsWith("2026-1.yaml", index.TargetFileFor(new DateOnly(2026, 11, 4), scenario.MenuRoot));
    }

    [Fact]
    public void A_brand_new_date_goes_to_its_month_file_even_beside_year_files()
    {
        using var scenario = FixtureScenario.Open("sharded");

        var index = MenuShardIndex.Load(scenario.MenuRoot, new DateOnly(2026, 1, 1), new DateOnly(2026, 12, 31));

        // 2026-08-15 is in no file yet; the old shards are not where new dates go.
        Assert.Equal(
            Path.Combine(scenario.MenuRoot, "2026", "2026-08.yaml"),
            index.TargetFileFor(new DateOnly(2026, 8, 15), scenario.MenuRoot));
    }

    [Fact]
    public async Task Year_files_split_into_months_and_read_the_same()
    {
        using var scenario = FixtureScenario.Open("sharded");

        var before = MenuShardIndex.LoadAll(scenario.MenuRoot).Range(DateOnly.MinValue, DateOnly.MaxValue)
            .Select(d => (d.Date, Titles: string.Join('|', d.Slots.Select(s => $"{s.Slot}={s.Entry.Title}"))))
            .ToList();

        var result = await scenario.Store.SplitYearFilesAsync(CancellationToken.None);

        Assert.Empty(result.Skipped);
        Assert.Equal(["2026-1.yaml", "2026.yaml"], result.Split.Order());
        Assert.All(scenario.MenuFileNames().Where(n => n != "requests.yaml"), name => Assert.Matches(@"^2026/2026-\d\d\.yaml$", name));

        var after = MenuShardIndex.LoadAll(scenario.MenuRoot);
        Assert.Empty(after.Issues);
        Assert.Equal(before, after.Range(DateOnly.MinValue, DateOnly.MaxValue)
            .Select(d => (d.Date, Titles: string.Join('|', d.Slots.Select(s => $"{s.Slot}={s.Entry.Title}"))))
            .ToList());

        // Once is enough: a second start finds nothing to do.
        Assert.Empty((await scenario.Store.SplitYearFilesAsync(CancellationToken.None)).Split);
    }

    [Fact]
    public async Task A_year_file_that_does_not_read_cleanly_is_left_alone()
    {
        using var scenario = FixtureScenario.Open("legacy");
        var names = scenario.MenuFileNames().ToList();

        var result = await scenario.Store.SplitYearFilesAsync(CancellationToken.None);

        Assert.NotEmpty(result.Skipped);
        Assert.All(result.Skipped, reason => Assert.DoesNotContain(reason, result.Split));
        Assert.Subset(scenario.MenuFileNames().ToHashSet(), names.Where(n => result.Skipped.Any(s => s.StartsWith(n, StringComparison.Ordinal))).ToHashSet());
    }

    [Fact]
    public void A_week_spanning_new_year_loads_both_years()
    {
        using var scenario = FixtureScenario.Open("year-boundary");

        var response = scenario.Store.LoadRange(new DateOnly(2025, 12, 29), new DateOnly(2026, 1, 4));

        Assert.Equal(7, response.Days.Count);
        Assert.Empty(response.Issues);

        Assert.Equal("Reveillon", TitleAt(response, new DateOnly(2025, 12, 31), "dinner"));
        Assert.Equal("Raclette", TitleAt(response, new DateOnly(2026, 1, 4), "dinner"));
    }

    [Fact]
    public void The_same_date_in_two_shards_is_reported_not_silently_merged()
    {
        using var scenario = FixtureScenario.Open("duplicates");

        var response = scenario.Store.LoadRange(new DateOnly(2026, 3, 4), new DateOnly(2026, 3, 4));

        var issue = Assert.Single(response.Issues, i => i.Date == new DateOnly(2026, 3, 4));
        Assert.Contains("2026.yaml", issue.Message);
        Assert.Contains("2026-1.yaml", issue.Message);

        // One of them wins deterministically rather than both being combined.
        Assert.Equal("Poulet basquaise", TitleAt(response, new DateOnly(2026, 3, 4), "dinner"));
    }

    [Fact]
    public void A_duplicated_slot_surfaces_as_a_cell_holding_two_entries()
    {
        using var scenario = FixtureScenario.Open("duplicates");

        var response = scenario.Store.LoadRange(new DateOnly(2026, 3, 2), new DateOnly(2026, 3, 3));

        var repeatedKey = CellAt(response, new DateOnly(2026, 3, 2), "dinner");
        Assert.True(repeatedKey.IsDuplicated);
        Assert.Equal(["Tartiflette", "Chili sin carne"], repeatedKey.Entries.Select(e => e.Title));

        var sequenceForm = CellAt(response, new DateOnly(2026, 3, 3), "lunch");
        Assert.True(sequenceForm.IsDuplicated);
        Assert.Equal(["Quiche", "Salade"], sequenceForm.Entries.Select(e => e.Title));
    }

    [Fact]
    public void Every_configured_slot_gets_a_cell_even_when_empty()
    {
        using var scenario = FixtureScenario.Open("basic");

        var response = scenario.Store.LoadRange(new DateOnly(2026, 9, 26), new DateOnly(2026, 9, 26));

        // The week grid renders one cell per slot per day; an empty cell is the
        // "add here" target, so the store has to produce it.
        var day = Assert.Single(response.Days);
        Assert.Equal(4, day.Cells.Count);
        Assert.Single(day.Cells, c => c.Slot == "dinner" && !c.IsEmpty);
        Assert.Equal(3, day.Cells.Count(c => c.IsEmpty));
    }

    [Fact]
    public void A_slot_missing_from_config_still_appears()
    {
        using var scenario = FixtureScenario.Open("legacy");

        // 'brunch' is in the data but not in config. Renaming a slot must not make
        // meals silently vanish.
        var response = scenario.Store.LoadRange(new DateOnly(2027, 2, 1), new DateOnly(2027, 2, 1));

        Assert.Equal("Oeufs benedicte", TitleAt(response, new DateOnly(2027, 2, 1), "brunch"));
    }

    [Fact]
    public async Task Upsert_writes_to_disk_and_reads_back()
    {
        using var scenario = FixtureScenario.Open("basic");

        var date = new DateOnly(2026, 9, 26);
        var result = await scenario.Store.UpsertAsync(date, "lunch", new MenuEntry
        {
            Title = "Tarte aux poireaux",
            Notes = "Pate feuilletee",
        });

        Assert.True(result.Success);

        var yaml = scenario.ReadMenuFile("2026.yaml");
        Assert.Contains("Tarte aux poireaux", yaml);

        Assert.Equal("Tarte aux poireaux", TitleAt(
            scenario.Store.LoadRange(date, date), date, "lunch"));
    }

    [Fact]
    public async Task Upsert_on_a_new_date_creates_its_month_file()
    {
        using var scenario = FixtureScenario.Open("empty");

        var date = new DateOnly(2027, 4, 1);
        var result = await scenario.Store.UpsertAsync(date, "dinner", new MenuEntry { Title = "Poisson d'avril" });

        Assert.True(result.Success);
        Assert.Equal(["2027/2027-04.yaml"], scenario.MenuFileNames());
    }

    [Fact]
    public async Task Delete_removes_one_entry_and_leaves_the_rest()
    {
        using var scenario = FixtureScenario.Open("basic");

        var date = new DateOnly(2026, 9, 22);
        var before = scenario.Store.LoadRange(date, date);
        Assert.False(CellAt(before, date, "lunch").IsEmpty);

        Assert.True((await scenario.Store.DeleteAsync(date, "lunch")).Success);

        var after = scenario.Store.LoadRange(date, date);
        Assert.True(CellAt(after, date, "lunch").IsEmpty);
        Assert.Equal("Chili sin carne", TitleAt(after, date, "dinner"));
    }

    [Fact]
    public async Task Deleting_one_of_a_duplicated_pair_leaves_the_other()
    {
        using var scenario = FixtureScenario.Open("duplicates");

        var date = new DateOnly(2026, 3, 2);

        // This is how the UI resolves the flagged duplicate state: keep one, drop
        // the other, addressed by its index within the cell.
        Assert.True((await scenario.Store.DeleteAsync(date, "dinner", entryIndex: 1)).Success);

        var cell = CellAt(scenario.Store.LoadRange(date, date), date, "dinner");
        Assert.False(cell.IsDuplicated);
        Assert.Equal("Tartiflette", cell.Entries.Single().Title);
    }

    [Fact]
    public async Task A_stale_version_is_refused_rather_than_overwriting()
    {
        using var scenario = FixtureScenario.Open("basic");

        var date = new DateOnly(2026, 9, 21);
        var stale = scenario.Store.LoadRange(date, date).Version;

        // Someone else saves first.
        await scenario.Store.UpsertAsync(date, "lunch", new MenuEntry { Title = "Something else" });

        var result = await scenario.Store.UpsertAsync(
            date, "lunch", new MenuEntry { Title = "My edit" }, expectedVersion: stale);

        Assert.False(result.Success);
        Assert.True(result.Conflict);
        Assert.Equal("Something else", TitleAt(scenario.Store.LoadRange(date, date), date, "lunch"));
    }

    [Fact]
    public async Task A_view_of_one_year_can_move_into_the_next_once_its_file_exists()
    {
        using var scenario = FixtureScenario.Open("basic");

        var december = new DateOnly(2026, 12, 15);
        var january = new DateOnly(2027, 1, 4);

        // Next year's file exists already, as it does after the first meal planned there.
        await scenario.Store.UpsertAsync(december, "dinner", new MenuEntry { Title = "Chili" });
        await scenario.Store.UpsertAsync(january.AddDays(1), "dinner", new MenuEntry { Title = "Soupe" });

        // A December week reads only 2026; the move reads 60 days ahead, so 2027 too.
        // Both must agree on the version, or the drag fails as a conflict nobody caused.
        var version = scenario.Store.LoadRange(december.AddDays(-1), december.AddDays(5)).Version;

        var result = await scenario.Store.MoveAsync(
            december, "dinner", 0, january, "dinner", expectedVersion: version);

        Assert.True(result.Success, result.Error);
        Assert.Equal("Chili", TitleAt(scenario.Store.LoadRange(january, january), january, "dinner"));

        // And an edit from a view spanning New Year checks against the same version.
        var spanning = scenario.Store.LoadRange(new DateOnly(2026, 12, 28), new DateOnly(2027, 1, 3)).Version;
        var edit = await scenario.Store.UpsertAsync(
            new DateOnly(2026, 12, 29), "lunch", new MenuEntry { Title = "Restes" }, expectedVersion: spanning);

        Assert.True(edit.Success);
    }

    [Fact]
    public async Task Default_eaters_fill_only_the_gaps_and_empty_slots_become_untitled_meals()
    {
        using var scenario = FixtureScenario.Open("basic");

        var saturday = new DateOnly(2027, 6, 5);
        var sunday = saturday.AddDays(1);

        await scenario.Store.UpsertAsync(saturday, "lunch", new MenuEntry { Title = "Galettes" });
        await scenario.Store.UpsertAsync(saturday, "dinner", new MenuEntry { Title = "Pizza", Eaters = ["G"] });

        var result = await scenario.Store.ApplyDefaultEatersAsync(saturday, sunday, EaterDefaults.BuiltIn());
        Assert.True(result.Success, result.Error);

        var range = scenario.Store.LoadRange(saturday, sunday);
        MenuEntry At(DateOnly d, string slot) => CellAt(range, d, slot).Entries.Single();

        // Nobody marked: the usual people.
        Assert.Equal(["G", "A", "O", "C"], At(saturday, "lunch").Eaters);

        // Already marked: left alone.
        Assert.Equal(["G"], At(saturday, "dinner").Eaters);

        // Empty: an untitled meal with who is eating.
        Assert.Equal(string.Empty, At(sunday, "lunch").Title);
        Assert.Equal(["A", "O", "C"], At(sunday, "dinner").Eaters);

        // Slots with no rule stay empty.
        Assert.True(CellAt(range, sunday, "gouter").IsEmpty);

        // And an untitled meal is written without a title line.
        Assert.DoesNotContain("title: ''", scenario.ReadMenuFile("2027/2027-06.yaml"));

        // A second run changes nothing.
        var before = scenario.ReadMenuFile("2027/2027-06.yaml");
        await scenario.Store.ApplyDefaultEatersAsync(saturday, sunday, EaterDefaults.BuiltIn());
        Assert.Equal(before, scenario.ReadMenuFile("2027/2027-06.yaml"));
    }

    [Fact]
    public async Task Writing_leaves_every_other_day_untouched()
    {
        using var scenario = FixtureScenario.Open("basic");

        // A write rewrites the whole shard file, so the risk is losing days that
        // were not being edited. Compare the full before/after set rather than
        // spot-checking a few titles.
        var before = Titles(scenario.ReadMenuFile("2026.yaml"));
        Assert.NotEmpty(before);

        await scenario.Store.UpsertAsync(new DateOnly(2026, 9, 26), "lunch", new MenuEntry { Title = "Ajout" });

        var after = Titles(scenario.ReadMenuFile("2026.yaml"));

        Assert.Empty(before.Except(after));
        Assert.Equal(["Ajout"], after.Except(before));
    }

    private static HashSet<string> Titles(string yaml) =>
    [
        .. MenuYamlReader.Read("2026.yaml", yaml)
            .Days
            .SelectMany(day => day.Slots)
            .Select(slot => slot.Entry.Title),
    ];

    [Fact]
    public void Titles_are_offered_for_autocomplete()
    {
        using var scenario = FixtureScenario.Open("basic");

        var titles = scenario.Store.KnownTitles();

        Assert.Contains("Tartiflette", titles);
        Assert.Equal(titles.Count, titles.Distinct(StringComparer.OrdinalIgnoreCase).Count());
    }

    [Theory]
    [InlineData("empty")]
    [InlineData("basic")]
    [InlineData("sharded")]
    [InlineData("year-boundary")]
    [InlineData("duplicates")]
    [InlineData("legacy")]
    public void Every_scenario_loads_without_throwing(string name)
    {
        using var scenario = FixtureScenario.Open(name);

        // Whatever is in the folder, loading a week must produce a week. The
        // broken scenarios report issues; none of them may throw.
        var response = scenario.Store.LoadRange(new DateOnly(2026, 9, 21), new DateOnly(2026, 9, 27));

        Assert.Equal(7, response.Days.Count);
        Assert.NotNull(response.Version);
    }

    private static MenuCell CellAt(MenuRangeResponse response, DateOnly date, string slot) =>
        response.Days.Single(d => d.Date == date).Cells.Single(c =>
            string.Equals(c.Slot, slot, StringComparison.OrdinalIgnoreCase));

    private static string TitleAt(MenuRangeResponse response, DateOnly date, string slot) =>
        CellAt(response, date, slot).Entries.First().Title;
}
