using KitchenCore.Core.Config;
using KitchenCore.Core.Menu;
using KitchenCore.Core.Shopping;
using KitchenCore.Shared;

namespace KitchenCore.Tests;

/// <summary>
/// The articles to order for a meal: written under the entry, read back however
/// a person typed them, carried along by every operation that is not about them,
/// and shown on the weekly shopping list for the meals its trip covers.
/// </summary>
public class MenuArticleTests
{
    private static MenuYamlWriter Writer() => new(AppConfig.CreateDefault().OrderedSlots);

    private static readonly MenuArticle Salmon = new()
    {
        Title = "Pavés de saumon d'Ecosse x2 250g",
        Url = "https://auchan.lu/saumon-truite/17068-paves.html",
        Quantity = "1",
    };

    private static readonly MenuArticle Broccoli = new() { Title = "Brocoli 500 g" };

    private static MenuEntry SalmonLunch() => new()
    {
        Title = "Saumon poêlé, brocoli vapeur, quinoa",
        Eaters = ["G", "A"],
        Articles = [Salmon, Broccoli],
    };

    [Fact]
    public void Articles_are_written_under_the_entry_and_read_back()
    {
        var day = new MenuDayRecord(new DateOnly(2026, 12, 30), [new SlotEntry("lunch", SalmonLunch())]);

        var yaml = Writer().Write(2026, [day]).Replace("\r\n", "\n");

        Assert.Contains(
            "      articles:\n" +
            "        - title: Pavés de saumon d'Ecosse x2 250g\n" +
            "          url: https://auchan.lu/saumon-truite/17068-paves.html\n" +
            "          quantity: \"1\"\n" +
            "        - title: Brocoli 500 g\n",
            yaml);

        var entry = MenuYamlReader.Read("2026-12.yaml", yaml).Days.Single().Slots.Single().Entry;
        Assert.Equal([Salmon, Broccoli], entry.Articles);

        // And a second save changes nothing.
        Assert.Equal(yaml, Writer().Write(2026, MenuYamlReader.Read("2026-12.yaml", yaml).Days).Replace("\r\n", "\n"));
    }

    [Fact]
    public void No_articles_writes_no_articles_key()
    {
        var day = new MenuDayRecord(new DateOnly(2026, 12, 30), [new SlotEntry("lunch", new MenuEntry { Title = "Soupe" })]);

        Assert.DoesNotContain("articles", Writer().Write(2026, [day]));
    }

    [Fact]
    public void Hand_written_articles_are_tolerated()
    {
        var file = MenuYamlReader.Read("2026-12.yaml", """
            year: 2026
            days:
              2026-12-30:
                lunch:
                  title: Saumon
                  articles:
                    - Citron
                    - title: Saumon fumé
                    - title: Aneth
                      quantity: 1 botte
                    - url: https://example.com/nothing-to-call-it
                    - ""
            """);

        Assert.Empty(file.Issues);

        var articles = file.Days.Single().Slots.Single().Entry.Articles;

        // A bare line is a title; missing url and quantity are fine; no title is no article.
        Assert.Equal(
            [
                new MenuArticle { Title = "Citron" },
                new MenuArticle { Title = "Saumon fumé" },
                new MenuArticle { Title = "Aneth", Quantity = "1 botte" },
            ],
            articles);
    }

    [Fact]
    public async Task Articles_go_with_a_moved_meal_and_stay_with_a_copied_one()
    {
        using var scenario = FixtureScenario.Open("empty");

        var monday = new DateOnly(2026, 12, 28);
        await scenario.Store.UpsertAsync(monday, "lunch", SalmonLunch());

        var moved = await scenario.Store.MoveAsync(monday, "lunch", 0, monday.AddDays(1), "dinner");
        Assert.True(moved.Success, moved.Error);

        var copied = await scenario.Store.MoveAsync(monday.AddDays(1), "dinner", 0, monday.AddDays(2), "lunch", copy: true);
        Assert.True(copied.Success, copied.Error);

        var range = scenario.Store.LoadRange(monday, monday.AddDays(2));

        Assert.Equal([Salmon, Broccoli], EntryAt(range, monday.AddDays(1), "dinner").Articles);
        Assert.Equal([Salmon, Broccoli], EntryAt(range, monday.AddDays(2), "lunch").Articles);

        // What a move leaves behind for the people eating there is an untitled
        // meal: the articles belong to the dish, so they left with it.
        Assert.Empty(EntryAt(range, monday, "lunch").Articles);
    }

    [Fact]
    public async Task Articles_survive_a_shift_right_and_the_default_eaters()
    {
        using var scenario = FixtureScenario.Open("empty");

        var monday = new DateOnly(2026, 12, 28);
        await scenario.Store.UpsertAsync(monday, "dinner", new MenuEntry { Title = "Pâtes" });
        await scenario.Store.UpsertAsync(monday.AddDays(1), "dinner", SalmonLunch() with { Eaters = [] });

        // Pâtes lands on Tuesday; the salmon is pushed on to Wednesday.
        var shifted = await scenario.Store.MoveAsync(monday, "dinner", 0, monday.AddDays(1), "dinner", mode: DropMode.ShiftRight);
        Assert.True(shifted.Success, shifted.Error);

        await scenario.Store.ApplyDefaultEatersAsync(monday, monday.AddDays(3), EaterDefaults.BuiltIn());

        var salmon = EntryAt(scenario.Store.LoadRange(monday, monday.AddDays(3)), monday.AddDays(2), "dinner");
        Assert.Equal("Saumon poêlé, brocoli vapeur, quinoa", salmon.Title);
        Assert.Equal([Salmon, Broccoli], salmon.Articles);
        Assert.NotEmpty(salmon.Eaters);
    }

    [Fact]
    public async Task Articles_survive_splitting_a_year_file_into_months()
    {
        using var scenario = FixtureScenario.Open("basic");

        await scenario.Store.SplitYearFilesAsync(CancellationToken.None);

        var thursday = new DateOnly(2026, 9, 24);
        var chicken = EntryAt(scenario.Store.LoadRange(thursday, thursday), thursday, "dinner");

        // The fixture's four: two written in full, one a bare line, one for another list.
        Assert.Equal(4, chicken.Articles.Count);
        Assert.Equal("1", chicken.Articles[0].Quantity);
        Assert.Equal("Échalotes", chicken.Articles[2].Title);
        Assert.Equal("delhaize", chicken.Articles[3].List);
    }

    [Fact]
    public async Task Editing_another_field_keeps_the_articles()
    {
        using var scenario = FixtureScenario.Open("empty");

        var date = new DateOnly(2026, 12, 30);
        await scenario.Store.UpsertAsync(date, "lunch", SalmonLunch());

        var entry = EntryAt(scenario.Store.LoadRange(date, date), date, "lunch");
        await scenario.Store.UpsertAsync(date, "lunch", entry with { InCart = true });

        var after = EntryAt(scenario.Store.LoadRange(date, date), date, "lunch");
        Assert.True(after.InCart);
        Assert.Equal([Salmon, Broccoli], after.Articles);
    }

    [Fact]
    public async Task The_weekly_list_shows_the_articles_of_the_meals_its_trip_covers()
    {
        using var scenario = FixtureScenario.Open("empty");

        var week = new DateOnly(2026, 10, 12);
        await scenario.Shopping.SetScheduleAsync(week, new ShoppingScheduleUpdate
        {
            Order = new DateTime(2026, 10, 13, 20, 0, 0),
            Delivery = new DateTime(2026, 10, 15, 15, 0, 0),
            CoversFrom = new DateOnly(2026, 10, 15),
            CoversTo = new DateOnly(2026, 10, 21),
        });

        await scenario.Store.UpsertAsync(new DateOnly(2026, 10, 16), "dinner", SalmonLunch());
        await scenario.Store.UpsertAsync(new DateOnly(2026, 10, 16), "lunch", new MenuEntry { Title = "Sans articles" });
        await scenario.Store.UpsertAsync(new DateOnly(2026, 10, 15), "lunch", new MenuEntry { Title = "Omelette", Articles = [new MenuArticle { Title = "Oeufs x12" }] });

        // Outside the trip's span, before and after.
        await scenario.Store.UpsertAsync(new DateOnly(2026, 10, 14), "dinner", SalmonLunch());
        await scenario.Store.UpsertAsync(new DateOnly(2026, 10, 22), "dinner", SalmonLunch());

        var view = scenario.MenuArticles.For(new DateOnly(2026, 10, 14));

        Assert.Equal(week, view.Week);
        Assert.Equal(new DateOnly(2026, 10, 15), view.CoversFrom);
        Assert.Equal(new DateOnly(2026, 10, 21), view.CoversTo);

        // Only meals with articles, in date then slot order.
        Assert.Equal(
            [(new DateOnly(2026, 10, 15), "lunch", "Omelette"), (new DateOnly(2026, 10, 16), "dinner", "Saumon poêlé, brocoli vapeur, quinoa")],
            view.Meals.Select(m => (m.Date, m.Slot, m.Title)));
        // Each with its list resolved: none written is the weekly list.
        Assert.Equal([Salmon with { List = "auchan" }, Broccoli with { List = "auchan" }], view.Meals[1].Articles);
        Assert.False(view.Meals[1].InCart);
    }

    [Fact]
    public async Task Ticking_a_meal_group_sets_the_meal_in_the_cart()
    {
        using var scenario = FixtureScenario.Open("empty");

        var week = new DateOnly(2026, 10, 12);
        await scenario.Shopping.SetScheduleAsync(week, new ShoppingScheduleUpdate
        {
            Order = new DateTime(2026, 10, 13, 20, 0, 0),
            Delivery = new DateTime(2026, 10, 15, 15, 0, 0),
            CoversFrom = new DateOnly(2026, 10, 15),
            CoversTo = new DateOnly(2026, 10, 21),
        });

        var friday = new DateOnly(2026, 10, 16);
        await scenario.Store.UpsertAsync(friday, "dinner", SalmonLunch());

        var meal = scenario.MenuArticles.For(week).Meals.Single();
        var change = new ShoppingMealInCart
        {
            Date = meal.Date,
            Slot = meal.Slot,
            EntryIndex = meal.EntryIndex,
            Title = meal.Title,
            InCart = true,
        };

        var (refusal, write) = await scenario.MenuArticles.SetInCartAsync(week, change);

        Assert.Equal(ShoppingRefusal.None, refusal);
        Assert.True(write!.Success);

        // The meal's own flag, as the menu grid shows it, articles untouched.
        var entry = EntryAt(scenario.Store.LoadRange(friday, friday), friday, "dinner");
        Assert.True(entry.InCart);
        Assert.Equal([Salmon, Broccoli], entry.Articles);
        Assert.True(scenario.MenuArticles.For(week).Meals.Single().InCart);

        // A meal that is not (or no longer) what was shown is refused.
        Assert.Equal(ShoppingRefusal.NotFound, (await scenario.MenuArticles.SetInCartAsync(week, change with { Title = "Autre chose" })).Refusal);
        Assert.Equal(ShoppingRefusal.NotFound, (await scenario.MenuArticles.SetInCartAsync(week, change with { Date = new DateOnly(2026, 10, 30) })).Refusal);
    }

    private static readonly MenuArticle Wine = new() { Title = "Riesling 75 cl", Quantity = "1", List = "delhaize" };

    private static readonly MenuArticle Candles = new() { Title = "Bougies", List = "others" };

    [Fact]
    public void An_articles_list_is_written_after_its_other_fields_and_read_back()
    {
        var entry = new MenuEntry { Title = "Choucroute", Articles = [Salmon, Wine, Candles] };
        var day = new MenuDayRecord(new DateOnly(2026, 12, 30), [new SlotEntry("dinner", entry)]);

        var yaml = Writer().Write(2026, [day]).Replace("\r\n", "\n");

        Assert.Contains(
            "        - title: Riesling 75 cl\n" +
            "          quantity: \"1\"\n" +
            "          list: delhaize\n" +
            "        - title: Bougies\n" +
            "          list: others\n",
            yaml);

        // No list is the weekly list, and is not written at all.
        Assert.Equal(2, yaml.Split("list:").Length - 1);
        Assert.DoesNotContain("list:", yaml[..yaml.IndexOf("Riesling", StringComparison.Ordinal)]);

        var read = MenuYamlReader.Read("2026-12.yaml", yaml).Days.Single().Slots.Single().Entry;
        Assert.Equal([Salmon, Wine, Candles], read.Articles);
        Assert.Equal(yaml, Writer().Write(2026, MenuYamlReader.Read("2026-12.yaml", yaml).Days).Replace("\r\n", "\n"));
    }

    [Fact]
    public async Task An_unknown_list_falls_back_to_the_weekly_list_is_reported_and_is_kept()
    {
        using var scenario = FixtureScenario.Open("empty");

        scenario.WriteMenuFile("2026-12.yaml", """
            year: 2026
            days:
              2026-12-30:
                dinner:
                  title: Raclette
                  articles:
                    - title: Fromage à raclette
                      list: Delhaize
                    - title: Cornichons
                      list: carrefour
            """);

        var date = new DateOnly(2026, 12, 30);
        var range = scenario.Store.LoadRange(date, date);

        // Read, not refused: the unknown key is reported once, the known one
        // (whatever its case) is not.
        var issue = Assert.Single(range.Issues);
        Assert.Contains("carrefour", issue.Message);
        Assert.Equal(date, issue.Date);
        Assert.Equal("dinner", issue.Slot);

        var lists = scenario.Shopping.Definitions;
        var articles = EntryAt(range, date, "dinner").Articles;
        Assert.Equal("delhaize", MenuArticleLists.Resolve(lists, articles[0].List)!.Key);
        Assert.Equal("auchan", MenuArticleLists.Resolve(lists, articles[1].List)!.Key);

        // A write elsewhere in the month keeps the key as written, so fixing config fixes it.
        await scenario.Store.UpsertAsync(date.AddDays(1), "lunch", new MenuEntry { Title = "Soupe" });
        Assert.Contains("list: carrefour", scenario.ReadMenuFile("2026-12.yaml"));
    }

    [Fact]
    public void A_list_sent_by_a_client_is_stored_as_config_spells_it_and_not_at_all_for_the_week()
    {
        var lists = AppConfig.CreateDefault().Shopping.EffectiveLists;

        Assert.True(MenuArticleLists.TryNormalize(lists, null, out var none));
        Assert.Null(none);
        Assert.True(MenuArticleLists.TryNormalize(lists, "auchan", out var weekly));
        Assert.Null(weekly);
        Assert.True(MenuArticleLists.TryNormalize(lists, " Delhaize ", out var delhaize));
        Assert.Equal("delhaize", delhaize);
        Assert.False(MenuArticleLists.TryNormalize(lists, "carrefour", out _));
    }

    [Fact]
    public async Task Each_list_shows_only_its_own_articles_the_weekly_one_over_the_trip()
    {
        using var scenario = FixtureScenario.Open("empty");

        var week = new DateOnly(2026, 10, 12);
        await scenario.Shopping.SetScheduleAsync(week, new ShoppingScheduleUpdate
        {
            Order = new DateTime(2026, 10, 13, 20, 0, 0),
            Delivery = new DateTime(2026, 10, 15, 15, 0, 0),
            CoversFrom = new DateOnly(2026, 10, 15),
            CoversTo = new DateOnly(2026, 10, 21),
        });

        // One meal, two lists; one meal with only a Delhaize article; an unknown list.
        await scenario.Store.UpsertAsync(new DateOnly(2026, 10, 16), "dinner", new MenuEntry { Title = "Choucroute", Articles = [Salmon, Wine] });
        await scenario.Store.UpsertAsync(new DateOnly(2026, 10, 17), "dinner", new MenuEntry { Title = "Apéro", Articles = [Wine] });
        await scenario.Store.UpsertAsync(new DateOnly(2026, 10, 18), "lunch", new MenuEntry { Title = "Omelette", Articles = [Broccoli with { List = "nowhere" }] });

        var weekly = scenario.MenuArticles.For(week);

        Assert.Equal("auchan", weekly.List);
        Assert.Equal(["Choucroute", "Omelette"], weekly.Meals.Select(m => m.Title));
        Assert.Equal([Salmon with { List = "auchan" }], weekly.Meals[0].Articles);
        Assert.Equal("auchan", weekly.Meals[1].Articles.Single().List);

        // The same meal on the Delhaize tab, with its own share only.
        var delhaize = scenario.MenuArticles.ForList("delhaize", new DateOnly(2026, 10, 16));
        Assert.Equal(["Choucroute", "Apéro"], delhaize.Meals.Select(m => m.Title));
        Assert.Equal([Wine], delhaize.Meals[0].Articles);
        Assert.Empty(scenario.MenuArticles.ForList("others", new DateOnly(2026, 10, 16)).Meals);
    }

    [Fact]
    public async Task An_ad_hoc_list_looks_at_the_next_fourteen_days_from_today()
    {
        using var scenario = FixtureScenario.Open("empty");

        var today = new DateOnly(2026, 12, 26);
        var last = today.AddDays(ShoppingMenuArticlesView.AdHocWindowDays - 1);

        await scenario.Store.UpsertAsync(today.AddDays(-1), "dinner", new MenuEntry { Title = "Hier", Articles = [Wine] });
        await scenario.Store.UpsertAsync(today, "dinner", new MenuEntry { Title = "Aujourd'hui", Articles = [Wine] });
        await scenario.Store.UpsertAsync(last, "dinner", new MenuEntry { Title = "Dernier jour", Articles = [Wine] });
        await scenario.Store.UpsertAsync(last.AddDays(1), "dinner", new MenuEntry { Title = "Trop tard", Articles = [Wine] });

        var view = scenario.MenuArticles.ForList("delhaize", today);

        Assert.Equal(14, ShoppingMenuArticlesView.AdHocWindowDays);
        Assert.Equal(today, view.From);
        Assert.Equal(last, view.To);
        Assert.Equal(["Aujourd'hui", "Dernier jour"], view.Meals.Select(m => m.Title));

        // The tick from that tab: a meal in the window is set, one outside is not there.
        var meal = view.Meals[0];
        var change = new ShoppingMealInCart { Date = meal.Date, Slot = meal.Slot, EntryIndex = meal.EntryIndex, Title = meal.Title, InCart = true };

        Assert.Equal(ShoppingRefusal.None, (await scenario.MenuArticles.SetInCartForListAsync(today, change)).Refusal);
        Assert.True(scenario.MenuArticles.ForList("delhaize", today).Meals[0].InCart);
        Assert.Equal(
            ShoppingRefusal.NotFound,
            (await scenario.MenuArticles.SetInCartForListAsync(today, change with { Date = today.AddDays(-1), Title = "Hier" })).Refusal);
    }

    private static MenuEntry EntryAt(MenuRangeResponse range, DateOnly date, string slot) =>
        range.Days.Single(d => d.Date == date).Cells
            .Single(c => string.Equals(c.Slot, slot, StringComparison.OrdinalIgnoreCase))
            .Entries.Single();
}
