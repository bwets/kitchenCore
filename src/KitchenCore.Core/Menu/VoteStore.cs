using System.Globalization;
using KitchenCore.Core.Config;
using KitchenCore.Shared;
using YamlDotNet.Core;
using YamlDotNet.Core.Events;

namespace KitchenCore.Core.Menu;

/// <summary>
/// One vote as it sits in the file. Every field is kept as the text it was
/// written as, so a hand-edited vote that does not make sense -- seven stars, no
/// dish -- is reported and left out of the ratings, but survives the next write
/// instead of quietly disappearing.
/// </summary>
public sealed record VoteRecord
{
    public string? Dish { get; init; }

    public string? Stars { get; init; }

    public string? By { get; init; }

    /// <summary>yyyy-MM-dd: the dated meal the vote was given from.</summary>
    public string? Meal { get; init; }

    public string? Slot { get; init; }

    /// <summary>yyyy-MM-dd: the day of the vote. No time, on purpose: a time would help tell who voted.</summary>
    public string? At { get; init; }
}

/// <summary>Outcome of removing votes: how many went (0 when there was nothing to remove).</summary>
public sealed record VoteRemoveResult(bool Success, int Removed, string? Error = null);

/// <summary>Outcome of adding a vote; <see cref="Replaced"/> when it took the place of the person's earlier vote(s).</summary>
public sealed record VoteWriteResult(bool Success, string? Error = null, bool Replaced = false);

/// <summary>
/// The dish votes, in <c>data/menu/votes.yaml</c>: a plain sequence, created by the
/// first vote.
///
/// <code>
/// votes:
///   - dish: Saumon poêlé, brocoli vapeur, quinoa
///     stars: 4
///     by: G            # absent = anonymous
///     meal: 2026-12-30 # optional
///     slot: lunch      # optional
///     at: 2026-12-30
/// </code>
///
/// Anonymity is the point. Nothing here knows which device voted: the endpoint
/// does not pass it, the file has no field for it, and git commits this file on
/// its own under a neutral name (see <see cref="Git.GitSyncService"/>). Votes
/// are grouped per dish by <see cref="DishTitles.Key"/>, so the same dish served
/// on several dates shares one rating.
///
/// A named vote replaces that person's earlier votes for the same dish (same
/// loose key, any date): the person's latest rating is the one that counts. An
/// anonymous vote is always added -- there is nobody to match it to.
/// </summary>
public sealed class VoteStore(KitchenPaths paths, AppConfigLoader config)
{
    public const int MaxTitleLength = 200;

    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>What was read, what was wrong, and whether writing it back would lose anything.</summary>
    private sealed record VoteFile(List<VoteRecord> Votes, List<DataIssue> Issues, bool Writable);

    /// <summary>
    /// Checks a vote and puts it in canonical form: title trimmed, the person's
    /// key as config spells it. Null and the reason when it cannot be taken.
    /// </summary>
    public (NewVote? Vote, string? Error) Validate(NewVote vote)
    {
        var title = vote.Title?.Trim() ?? string.Empty;

        if (title.Length == 0)
        {
            return (null, "A dish title is required.");
        }

        if (title.Length > MaxTitleLength)
        {
            return (null, $"The dish title is longer than {MaxTitleLength} characters.");
        }

        if (vote.Stars is < 1 or > 5)
        {
            return (null, "Stars must be between 1 and 5.");
        }

        string? by = null;

        if (!string.IsNullOrWhiteSpace(vote.By))
        {
            by = config.Current.People
                .FirstOrDefault(p => string.Equals(p.Key, vote.By.Trim(), StringComparison.OrdinalIgnoreCase))?.Key;

            if (by is null)
            {
                return (null, "'by' must be one of the configured people, or left out for an anonymous vote.");
            }
        }

        var slot = string.IsNullOrWhiteSpace(vote.Slot) ? null : vote.Slot.Trim();

        if (slot is { Length: > 40 })
        {
            return (null, "That is not a slot.");
        }

        return (vote with { Title = title, By = by, Slot = slot }, null);
    }

    /// <summary>
    /// Records a vote already through <see cref="Validate"/>, dated <paramref name="today"/>.
    /// A named vote takes the place of the person's first earlier vote for the same
    /// dish, and any further ones (left by hand-editing) are removed; an anonymous
    /// vote, or a person's first for the dish, is appended. A vote that does not
    /// count (no dish, stars out of range) is never matched, so it is kept as written.
    /// </summary>
    public async Task<VoteWriteResult> AddAsync(NewVote vote, DateOnly today, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            var file = Load();

            if (!file.Writable)
            {
                // Rewriting a file that did not read would lose whatever is in it.
                return new VoteWriteResult(false, "votes.yaml could not be read, so no vote can be added until it is fixed.");
            }

            var record = new VoteRecord
            {
                Dish = vote.Title,
                Stars = vote.Stars.ToString(CultureInfo.InvariantCulture),
                By = vote.By,
                Meal = vote.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                Slot = vote.Slot,
                At = today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
            };

            List<int> earlier = vote.By is null ? [] : Earlier(file.Votes, DishTitles.Key(vote.Title), vote.By);

            if (earlier.Count == 0)
            {
                file.Votes.Add(record);
            }
            else
            {
                // In the first one's place, so the diff shows that vote changing.
                file.Votes[earlier[0]] = record;

                foreach (var index in earlier.Skip(1).Reverse())
                {
                    file.Votes.RemoveAt(index);
                }
            }

            Directory.CreateDirectory(paths.MenuRoot);

            var temp = paths.VotesFile + ".tmp";
            await File.WriteAllTextAsync(temp, Write(file.Votes), cancellationToken);
            File.Move(temp, paths.VotesFile, overwrite: true);

            return new VoteWriteResult(true, Replaced: earlier.Count > 0);
        }
        catch (IOException ex)
        {
            return new VoteWriteResult(false, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Removes the person's vote(s) for the dish (loose key, any date): what
    /// <see cref="AddAsync"/> would have replaced. How many went; 0 when they had
    /// none. A vote that never counted is not matched, as in <see cref="AddAsync"/>.
    /// Who may ask is the endpoint's business.
    /// </summary>
    public async Task<VoteRemoveResult> RemoveNamedAsync(string title, string by, CancellationToken cancellationToken = default)
    {
        var key = DishTitles.Key(title);
        return await RemoveAsync(votes => Earlier(votes, key, by), cancellationToken);
    }

    /// <summary>
    /// The counted anonymous votes for the dish, with their place in the file, for
    /// an admin deciding which to remove. In file order.
    /// </summary>
    public IReadOnlyList<AnonymousVote> AnonymousVotes(string title)
    {
        var key = DishTitles.Key(title);

        return
        [
            .. Load().Votes
                .Select((record, ordinal) => (Record: record, Ordinal: ordinal, Vote: Parse(record)))
                .Where(v => v.Vote is { By: null } parsed && parsed.Key == key)
                .Select(v => new AnonymousVote
                {
                    Ordinal = v.Ordinal,
                    Stars = v.Vote!.Value.Stars,
                    At = v.Vote.Value.At,
                    Meal = Date(v.Record.Meal),
                    Slot = string.IsNullOrWhiteSpace(v.Record.Slot) ? null : v.Record.Slot.Trim(),
                }),
        ];
    }

    /// <summary>
    /// Removes one anonymous vote, addressed by its <paramref name="ordinal"/> in the
    /// file and guarded by the dish (loose key), the stars and the day: if the vote
    /// there is not that one any more -- the file moved since it was listed -- nothing
    /// is removed. Never removes a named vote.
    /// </summary>
    public async Task<VoteRemoveResult> RemoveAnonymousAsync(
        int ordinal,
        string title,
        int stars,
        DateOnly? at,
        CancellationToken cancellationToken = default)
    {
        var key = DishTitles.Key(title);

        return await RemoveAsync(
            votes =>
                ordinal >= 0 && ordinal < votes.Count &&
                Parse(votes[ordinal]) is { By: null } vote &&
                vote.Key == key &&
                vote.Stars == stars &&
                vote.At == at
                    ? [ordinal]
                    : [],
            cancellationToken);
    }

    /// <summary>Removes the votes at the indexes <paramref name="find"/> picks, under the gate.</summary>
    private async Task<VoteRemoveResult> RemoveAsync(Func<List<VoteRecord>, List<int>> find, CancellationToken cancellationToken)
    {
        await _gate.WaitAsync(cancellationToken);

        try
        {
            var file = Load();

            if (!file.Writable)
            {
                return new VoteRemoveResult(false, 0, "votes.yaml could not be read, so no vote can be removed until it is fixed.");
            }

            var found = find(file.Votes);

            if (found.Count == 0)
            {
                return new VoteRemoveResult(true, 0);
            }

            foreach (var index in found.OrderDescending())
            {
                file.Votes.RemoveAt(index);
            }

            var temp = paths.VotesFile + ".tmp";
            await File.WriteAllTextAsync(temp, Write(file.Votes), cancellationToken);
            File.Move(temp, paths.VotesFile, overwrite: true);

            return new VoteRemoveResult(true, found.Count);
        }
        catch (IOException ex)
        {
            return new VoteRemoveResult(false, 0, ex.Message);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Every vote as stored, valid or not. For tests and for anyone curious.</summary>
    public IReadOnlyList<VoteRecord> Records() => Load().Votes;

    /// <summary>Anything wrong with the file, for the menu's issue list.</summary>
    public IReadOnlyList<DataIssue> Issues() => Load().Issues;

    /// <summary>One rating per dish; or only the dish matching <paramref name="title"/>, loosely.</summary>
    public IReadOnlyList<DishRating> Ratings(string? title = null)
    {
        var only = string.IsNullOrWhiteSpace(title) ? null : DishTitles.Key(title);
        var people = config.Current.People;

        var valid = Load().Votes
            .Select((record, order) => (Record: record, Order: order, Vote: Parse(record)))
            .Where(v => v.Vote is not null)
            .Select(v => (v.Record, v.Order, Vote: v.Vote!.Value))
            .Where(v => only is null || v.Vote.Key == only);

        return
        [
            .. valid
                .GroupBy(v => v.Vote.Key)
                .Select(group =>
                {
                    var votes = group.ToList();

                    // The latest vote names the dish: the most recent spelling of it.
                    var latest = votes.OrderBy(v => v.Vote.At ?? DateOnly.MinValue).ThenBy(v => v.Order).Last();

                    var byPerson = votes
                        .Where(v => v.Vote.By is not null)
                        .GroupBy(v => PersonKey(people, v.Vote.By!), StringComparer.OrdinalIgnoreCase)
                        .ToDictionary(g => g.Key, g => Tally(g.Select(v => v.Vote.Stars)), StringComparer.OrdinalIgnoreCase);

                    return new DishRating
                    {
                        Title = latest.Vote.Dish,
                        Key = group.Key,
                        Count = votes.Count,
                        Average = Tally(votes.Select(v => v.Vote.Stars)).Average,
                        ByPerson = byPerson,
                        Anonymous = Tally(votes.Where(v => v.Vote.By is null).Select(v => v.Vote.Stars)),
                        LastVote = votes.Max(v => v.Vote.At),
                    };
                })
                .OrderBy(r => r.Title, StringComparer.CurrentCultureIgnoreCase),
        ];
    }

    /// <summary>Where the person's counted votes for the dish are, in file order.</summary>
    private static List<int> Earlier(List<VoteRecord> votes, string key, string by) =>
    [
        .. votes
            .Select((record, index) => (Vote: Parse(record), Index: index))
            .Where(v => v.Vote is { } parsed &&
                        parsed.Key == key &&
                        string.Equals(parsed.By, by, StringComparison.OrdinalIgnoreCase))
            .Select(v => v.Index),
    ];

    private readonly record struct ParsedVote(string Dish, string Key, int Stars, string? By, DateOnly? At);

    /// <summary>A vote that counts, or null: it needs a dish and 1 to 5 stars.</summary>
    private static ParsedVote? Parse(VoteRecord record)
    {
        if (string.IsNullOrWhiteSpace(record.Dish) ||
            !int.TryParse(record.Stars, NumberStyles.Integer, CultureInfo.InvariantCulture, out var stars) ||
            stars is < 1 or > 5)
        {
            return null;
        }

        var dish = record.Dish.Trim();

        return new ParsedVote(
            dish,
            DishTitles.Key(dish),
            stars,
            string.IsNullOrWhiteSpace(record.By) ? null : record.By.Trim(),
            Date(record.At));
    }

    private static string PersonKey(IReadOnlyList<PersonDefinition> people, string by) =>
        people.FirstOrDefault(p => string.Equals(p.Key, by, StringComparison.OrdinalIgnoreCase))?.Key ?? by;

    private static VoteTally Tally(IEnumerable<int> stars)
    {
        var list = stars.ToList();

        return list.Count == 0
            ? new VoteTally()
            : new VoteTally { Count = list.Count, Average = Math.Round(list.Average(), 2) };
    }

    private static DateOnly? Date(string? text) =>
        DateOnly.TryParseExact(text?.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
            ? date
            : null;

    /// <summary>
    /// Reads the file the forgiving way, like the menu: anything odd is an issue,
    /// never an exception. Only a file that does not parse, or is not shaped like
    /// <c>votes:</c> plus a sequence, is left unwritable.
    /// </summary>
    private VoteFile Load()
    {
        const string name = "votes.yaml";
        var votes = new List<VoteRecord>();
        var issues = new List<DataIssue>();

        if (!File.Exists(paths.VotesFile))
        {
            return new VoteFile(votes, issues, Writable: true);
        }

        YamlTree? root;

        try
        {
            root = YamlTree.Parse(File.ReadAllText(paths.VotesFile));
        }
        catch (Exception ex) when (ex is YamlException or IOException or InvalidOperationException)
        {
            issues.Add(new DataIssue { Message = $"The votes could not be read: {ex.Message}", File = name });
            return new VoteFile(votes, issues, Writable: false);
        }

        if (root is null)
        {
            return new VoteFile(votes, issues, Writable: true);
        }

        if (root is not YamlTree.Mapping map ||
            map.Get("votes") is not { } node ||
            (node is not YamlTree.Sequence && node is not YamlTree.Scalar { Value.Length: 0 }))
        {
            issues.Add(new DataIssue { Message = "votes.yaml should hold 'votes:' and a list; no vote was read from it.", File = name });
            return new VoteFile(votes, issues, Writable: false);
        }

        var items = node is YamlTree.Sequence sequence ? sequence.Items : [];

        for (var i = 0; i < items.Count; i++)
        {
            var record = items[i] switch
            {
                YamlTree.Mapping vote => new VoteRecord
                {
                    Dish = Text(vote.Get("dish")),
                    Stars = Text(vote.Get("stars")),
                    By = Text(vote.Get("by")),
                    Meal = Text(vote.Get("meal")),
                    Slot = Text(vote.Get("slot")),
                    At = Text(vote.Get("at")),
                },

                // A bare line is most likely a dish somebody meant to vote for;
                // kept as one, so the next write does not drop it.
                YamlTree.Scalar { Value.Length: > 0 } bare => new VoteRecord { Dish = bare.Value },
                _ => null,
            };

            if (record is null)
            {
                continue;
            }

            if (Parse(record) is null)
            {
                issues.Add(new DataIssue
                {
                    Message = $"Vote {i + 1} in votes.yaml needs a dish and 1 to 5 stars, so it was not counted.",
                    File = name,
                });
            }
            else if (record.At is not null && Date(record.At) is null)
            {
                issues.Add(new DataIssue { Message = $"Vote {i + 1} in votes.yaml has a date that is not yyyy-MM-dd.", File = name });
            }

            votes.Add(record);
        }

        return new VoteFile(votes, issues, Writable: true);
    }

    private static string? Text(YamlTree? node) =>
        node is YamlTree.Scalar { Value.Length: > 0 } scalar ? scalar.Value : null;

    /// <summary>Keys in one fixed order and only those that are set, so a diff shows exactly the new vote.</summary>
    private static string Write(IReadOnlyList<VoteRecord> votes)
    {
        var output = new StringWriter { NewLine = "\n" };
        var emitter = new Emitter(output, new EmitterSettings().WithBestIndent(2).WithIndentedSequences());

        emitter.Emit(new StreamStart());
        emitter.Emit(new DocumentStart(null, null, isImplicit: true));
        emitter.Emit(new MappingStart(null, null, true, MappingStyle.Block));
        emitter.Emit(Plain("votes"));
        emitter.Emit(new SequenceStart(null, null, true, SequenceStyle.Block));

        foreach (var vote in votes)
        {
            emitter.Emit(new MappingStart(null, null, true, MappingStyle.Block));
            Field(emitter, "dish", vote.Dish, plain: false);
            Field(emitter, "stars", vote.Stars, plain: int.TryParse(vote.Stars, out _));
            Field(emitter, "by", vote.By, plain: false);
            Field(emitter, "meal", vote.Meal, plain: Date(vote.Meal) is not null);
            Field(emitter, "slot", vote.Slot, plain: false);
            Field(emitter, "at", vote.At, plain: Date(vote.At) is not null);
            emitter.Emit(new MappingEnd());
        }

        emitter.Emit(new SequenceEnd());
        emitter.Emit(new MappingEnd());
        emitter.Emit(new DocumentEnd(isImplicit: true));
        emitter.Emit(new StreamEnd());

        return output.ToString();

        static void Field(Emitter emitter, string key, string? value, bool plain)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }

            emitter.Emit(Plain(key));

            // Numbers and dates plain, as a person would write them; text lets the
            // emitter quote whatever needs quoting.
            emitter.Emit(new YamlDotNet.Core.Events.Scalar(null, null, value, plain ? ScalarStyle.Plain : ScalarStyle.Any, true, false));
        }
    }

    private static YamlDotNet.Core.Events.Scalar Plain(string value) => new(null, null, value, ScalarStyle.Plain, true, false);
}
