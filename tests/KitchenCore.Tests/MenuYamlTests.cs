using KitchenCore.Core.Config;
using KitchenCore.Core.Menu;
using KitchenCore.Shared;

namespace KitchenCore.Tests;

/// <summary>
/// Reading and writing a shard file. The rules under test are the two the format
/// depends on: nothing in a hand-edited file may throw, and re-saving an
/// unchanged file must produce an identical file.
/// </summary>
public class MenuYamlTests
{
    private static MenuYamlWriter Writer() => new(AppConfig.CreateDefault().OrderedSlots);

    [Fact]
    public void Reads_a_day_with_every_entry_field()
    {
        var file = MenuYamlReader.Read("2026.yaml", """
            year: 2026
            days:
              2026-09-23:
                lunch:
                  title: Steak / pates / pesto
                  notes: |
                    Sortir la viande le matin.
                  links:
                    - https://example.com/pesto
                    - https://example.com/steak
            """);

        Assert.Empty(file.Issues);
        Assert.Equal(2026, file.Year);

        var entry = Assert.Single(file.Days).Slots.Single().Entry;
        Assert.Equal("Steak / pates / pesto", entry.Title);
        Assert.Equal("Sortir la viande le matin.", entry.Notes!.Trim());
        Assert.Equal(2, entry.Links.Count);
        Assert.Equal(EntryStatus.Planned, entry.Status);
    }

    [Fact]
    public void Round_trips_without_drift()
    {
        const string yaml = """
            year: 2026
            days:
              2026-09-21:
                lunch:
                  title: Croque-monsieur
                dinner:
                  title: Soupe potiron
                  notes: |
                    Garder la moitie pour mardi.
              2026-09-22:
                gouter:
                  title: Crepes
                  links:
                    - https://example.com/crepes
            """;

        var once = Writer().Write(2026, MenuYamlReader.Read("2026.yaml", yaml).Days);
        var twice = Writer().Write(2026, MenuYamlReader.Read("2026.yaml", once).Days);

        // Re-saving an unchanged file must not produce a diff -- the data folder
        // is git-synced, so churn here is churn in every commit.
        Assert.Equal(once, twice);
    }

    [Fact]
    public void Repeated_slot_key_is_kept_and_flagged_not_merged()
    {
        // Invalid YAML strictly speaking, but exactly what hand-editing produces.
        var file = MenuYamlReader.Read("2026.yaml", """
            year: 2026
            days:
              2026-03-02:
                dinner:
                  title: Tartiflette
                dinner:
                  title: Chili
            """);

        var day = Assert.Single(file.Days);
        Assert.True(day.HasDuplicateSlots);
        Assert.Equal(["Tartiflette", "Chili"], day.ForSlot("dinner").Select(s => s.Entry.Title));

        var issue = Assert.Single(file.Issues, i => i.Slot == "dinner");
        Assert.Equal(new DateOnly(2026, 3, 2), issue.Date);
    }

    [Fact]
    public void Sequence_form_reads_as_several_entries_in_one_slot()
    {
        var file = MenuYamlReader.Read("2026.yaml", """
            year: 2026
            days:
              2026-03-03:
                lunch:
                  - title: Quiche
                  - title: Salade
            """);

        var day = Assert.Single(file.Days);
        Assert.Equal(["Quiche", "Salade"], day.ForSlot("lunch").Select(s => s.Entry.Title));
        Assert.True(day.HasDuplicateSlots);
    }

    [Fact]
    public void Duplicates_are_written_back_as_a_sequence_never_a_repeated_key()
    {
        var day = new MenuDayRecord(new DateOnly(2026, 3, 2),
        [
            new SlotEntry("dinner", new MenuEntry { Title = "Tartiflette" }),
            new SlotEntry("dinner", new MenuEntry { Title = "Chili" }),
        ]);

        var yaml = Writer().Write(2026, [day]);

        // One 'dinner:' key holding a sequence, so a strict parser still accepts it.
        Assert.Equal(1, CountOccurrences(yaml, "dinner:"));
        Assert.Contains("- title: Tartiflette", yaml);
        Assert.Contains("- title: Chili", yaml);

        // ...and it survives a trip back through the reader.
        var reread = MenuYamlReader.Read("2026.yaml", yaml);
        Assert.Equal(["Tartiflette", "Chili"],
            Assert.Single(reread.Days).ForSlot("dinner").Select(s => s.Entry.Title));
    }

    [Fact]
    public void Writes_days_in_ascending_order_and_slots_in_configured_order()
    {
        var yaml = Writer().Write(2026,
        [
            new MenuDayRecord(new DateOnly(2026, 5, 9),
                [new SlotEntry("dinner", new MenuEntry { Title = "B" })]),
            new MenuDayRecord(new DateOnly(2026, 5, 1),
            [
                // Deliberately out of configured order: dinner(30) before lunch(10).
                new SlotEntry("dinner", new MenuEntry { Title = "Late" }),
                new SlotEntry("lunch", new MenuEntry { Title = "Early" }),
            ]),
        ]);

        Assert.True(yaml.IndexOf("2026-05-01", StringComparison.Ordinal) <
                    yaml.IndexOf("2026-05-09", StringComparison.Ordinal));
        Assert.True(yaml.IndexOf("lunch:", StringComparison.Ordinal) <
                    yaml.IndexOf("dinner:", StringComparison.Ordinal));
    }

    [Fact]
    public void Default_status_is_not_written_but_a_request_is()
    {
        var planned = Writer().Write(2026, [new MenuDayRecord(new DateOnly(2026, 5, 1),
            [new SlotEntry("lunch", new MenuEntry { Title = "Soupe" })])]);

        Assert.DoesNotContain("status:", planned);

        var requested = Writer().Write(2026, [new MenuDayRecord(new DateOnly(2026, 5, 1),
        [
            new SlotEntry("lunch", new MenuEntry
            {
                Title = "Lasagnes",
                Status = EntryStatus.Requested,
                RequestedBy = "Emma",
            }),
        ])]);

        Assert.Contains("status: requested", requested);
        Assert.Contains("requestedBy: Emma", requested);
    }

    [Fact]
    public void A_one_line_note_stays_a_plain_scalar()
    {
        // It used to come back as a folded '>' block, because the trailing
        // newline meant for the literal form was being added unconditionally.
        // That made a hand-written file look mangled after its first save.
        var yaml = Writer().Write(2026, [new MenuDayRecord(new DateOnly(2026, 5, 1),
            [new SlotEntry("lunch", new MenuEntry { Title = "Soupe", Notes = "Sans sel" })])]);

        Assert.Contains("notes: Sans sel", yaml);
        Assert.DoesNotContain("notes: >", yaml);
    }

    [Fact]
    public void A_multi_line_note_stays_a_literal_block()
    {
        var yaml = Writer().Write(2026, [new MenuDayRecord(new DateOnly(2026, 5, 1),
            [new SlotEntry("lunch", new MenuEntry { Title = "Soupe", Notes = "Une ligne\nEt une autre" })])]);

        Assert.Contains("notes: |", yaml);

        var reread = MenuYamlReader.Read("2026.yaml", yaml);
        Assert.Equal("Une ligne\nEt une autre",
            Assert.Single(reread.Days).Slots.Single().Entry.Notes!.TrimEnd());
    }

    [Fact]
    public void Who_is_eating_and_the_cart_tick_round_trip_on_one_line_each()
    {
        var yaml = Writer().Write(2026, [new MenuDayRecord(new DateOnly(2026, 5, 1),
            [new SlotEntry("dinner", new MenuEntry { Title = "Chili", Eaters = ["G", "A"], InCart = true })])]);

        Assert.Contains("who: [G, A]", yaml);
        Assert.Contains("inCart: true", yaml);

        var entry = Assert.Single(MenuYamlReader.Read("2026.yaml", yaml).Days).Slots.Single().Entry;
        Assert.Equal(["G", "A"], entry.Eaters);
        Assert.True(entry.InCart);
    }

    [Fact]
    public void Who_is_eating_can_be_hand_written_as_plain_initials()
    {
        var file = MenuYamlReader.Read("2026.yaml", """
            year: 2026
            days:
              2026-05-01:
                dinner:
                  title: Chili
                  who: G A, O
            """);

        Assert.Equal(["G", "A", "O"], Assert.Single(file.Days).Slots.Single().Entry.Eaters);
    }

    [Fact]
    public void Eating_out_round_trips_and_needs_no_dish_or_cart()
    {
        var yaml = Writer().Write(2026, [new MenuDayRecord(new DateOnly(2026, 5, 1),
            [new SlotEntry("dinner", new MenuEntry { Title = string.Empty, Eaters = ["A"], EatingOut = true })])]);

        Assert.Contains("eatingOut: true", yaml);
        var entry = Assert.Single(MenuYamlReader.Read("2026.yaml", yaml).Days).Slots.Single().Entry;
        Assert.True(entry.EatingOut);

        // Nothing to buy and nothing to name: only who is out matters.
        Assert.True(MenuCompleteness.IsDone(entry));
        Assert.False(MenuCompleteness.IsDone(entry with { Eaters = [] }));

        // And it is not a placeholder a dropped dish would fill without asking.
        Assert.False(DropResolver.IsUntitled(entry));
    }

    [Fact]
    public void A_question_mark_or_nobody_eating_is_not_yet_defined()
    {
        Assert.False(MenuCompleteness.IsDefined(new MenuEntry { Title = "?", Eaters = ["G"] }));
        Assert.False(MenuCompleteness.IsDefined(new MenuEntry { Title = "Chili" }));
        Assert.True(MenuCompleteness.IsDefined(new MenuEntry { Title = "Chili", Eaters = ["G"] }));

        // Decided is not done: the ingredients still have to go in the cart.
        Assert.False(MenuCompleteness.IsDone(new MenuEntry { Title = "Chili", Eaters = ["G"] }));
        Assert.True(MenuCompleteness.IsDone(new MenuEntry { Title = "Chili", Eaters = ["G"], InCart = true }));
    }

    [Theory]
    [InlineData("2026-12-19", "lunch", "G A O C")]   // Saturday
    [InlineData("2026-12-20", "lunch", "G A O C")]   // Sunday
    [InlineData("2026-12-15", "lunch", "G A")]       // Tuesday
    [InlineData("2026-12-18", "lunch", "G A")]       // Friday
    [InlineData("2026-12-16", "lunch", "G")]         // Wednesday
    [InlineData("2026-12-19", "dinner", "A O C")]
    [InlineData("2026-12-16", "dinner", "A O C")]
    [InlineData("2026-12-16", "gouter", "")]
    public void The_built_in_rules_say_who_usually_eats(string date, string slot, string expected)
    {
        var who = EaterDefaults.For(EaterDefaults.BuiltIn(), DateOnly.Parse(date, System.Globalization.CultureInfo.InvariantCulture), slot);

        Assert.Equal(expected, string.Join(' ', who));
    }

    [Fact]
    public void Sequences_are_indented_under_their_key()
    {
        // Matches the idiomatic hand-written form, so a file the app rewrites
        // still looks like one a person wrote.
        var yaml = Writer().Write(2026, [new MenuDayRecord(new DateOnly(2026, 5, 1),
        [
            new SlotEntry("lunch", new MenuEntry
            {
                Title = "Soupe",
                Links = ["https://example.com/a"],
            }),
        ])]);

        Assert.Contains("\n        - https://example.com/a", yaml);
    }

    [Fact]
    public void An_empty_file_is_not_an_error()
    {
        // A menu folder that exists but holds nothing yet is the normal first-run
        // state, so it must load silently rather than reporting a problem.
        var file = MenuYamlReader.Read("2026.yaml", string.Empty);

        Assert.Empty(file.Days);
        Assert.Empty(file.Issues);
    }

    [Theory]
    [InlineData("just a scalar")]
    [InlineData("- a\n- b")]
    [InlineData("year: 2026\ndays: not-a-mapping")]
    [InlineData("year: 2026\ndays:\n  not-a-date:\n    lunch:\n      title: x")]
    [InlineData("september:\n- 23:\n    lunch:\n        title: steak")]
    public void Unreadable_files_report_an_issue_rather_than_throwing(string yaml)
    {
        var file = MenuYamlReader.Read("2026.yaml", yaml);

        Assert.NotEmpty(file.Issues);
        Assert.All(file.Issues, i => Assert.False(string.IsNullOrWhiteSpace(i.Message)));
    }

    [Fact]
    public void Year_in_the_file_wins_over_the_filename_and_the_mismatch_is_reported()
    {
        var file = MenuYamlReader.Read("2026.yaml", "year: 2027\ndays:\n  2027-01-01:\n    lunch:\n      title: x");

        Assert.Equal(2027, file.Year);
        Assert.Contains(file.Issues, i => i.Message.Contains("2027") && i.Message.Contains("2026"));
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        var count = 0;
        var index = 0;

        while ((index = haystack.IndexOf(needle, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += needle.Length;
        }

        return count;
    }
}
