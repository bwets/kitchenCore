using System.Globalization;
using System.Text.RegularExpressions;
using KitchenCore.Shared;

namespace KitchenCore.Core.Menu;

/// <summary>
/// Knows which file every date lives in.
///
/// The menu is one file per month, <c>menu/2026/2026-12.yaml</c>. Year files from
/// before that -- <c>menu/2026.yaml</c>, and hand-split shards <c>2026-1.yaml</c> --
/// are still read, and their dates still written back to them, until
/// <see cref="MenuStore.SplitYearFilesAsync"/> splits them into months. So the
/// index globs both, merges them, and remembers where each date came from: edits
/// go back to their own file, and a new date goes to its month's file.
/// </summary>
public sealed partial class MenuShardIndex
{
    private readonly Dictionary<DateOnly, string> _dateToFile = [];
    private readonly Dictionary<DateOnly, MenuDayRecord> _days = [];
    private readonly List<DataIssue> _issues = [];

    private MenuShardIndex(IReadOnlyList<MenuFile> files)
    {
        Files = files;

        foreach (var file in files)
        {
            _issues.AddRange(file.Issues);

            foreach (var day in file.Days)
            {
                if (_dateToFile.TryGetValue(day.Date, out var existing))
                {
                    // Never silently merge across files: which file wins would
                    // decide where later edits land, and the answer would be
                    // invisible to whoever hand-split the year.
                    _issues.Add(new DataIssue
                    {
                        Message = $"{day.Date:yyyy-MM-dd} appears in both " +
                                  $"{Path.GetFileName(existing)} and {Path.GetFileName(file.Path)}. " +
                                  $"{Path.GetFileName(existing)} is being used; remove the duplicate.",
                        File = Path.GetFileName(file.Path),
                        Date = day.Date,
                    });

                    continue;
                }

                _dateToFile[day.Date] = file.Path;
                _days[day.Date] = day;
            }
        }
    }

    public IReadOnlyList<MenuFile> Files { get; }

    public IReadOnlyList<DataIssue> Issues => _issues;

    /// <summary>
    /// The menu's ETag: a hash over every menu file, not just the ones a range
    /// loaded. A view and a write load different spans -- a December week reads
    /// only 2026, a move reads 60 days past its target and so 2027 as well -- and
    /// per-span hashes made those disagree whenever another year's file existed:
    /// every drag in late autumn failed as "someone else changed this week".
    /// </summary>
    public static string VersionOf(string menuRoot) => MenuYamlReader.HashOf(string.Join('|', Candidates(menuRoot)
        .Select(c => c.Path)
        .OrderBy(path => path, StringComparer.OrdinalIgnoreCase)
        .Select(path => $"{Path.GetRelativePath(menuRoot, path).Replace('\\', '/')}:{MenuYamlReader.HashOf(File.ReadAllText(path))}")));

    public MenuDayRecord? Day(DateOnly date) => _days.GetValueOrDefault(date);

    public IEnumerable<MenuDayRecord> Range(DateOnly from, DateOnly to) =>
        _days.Values.Where(d => d.Date >= from && d.Date <= to).OrderBy(d => d.Date);

    /// <summary>The file a date currently lives in, or null if it is not stored yet.</summary>
    public string? FileFor(DateOnly date) => _dateToFile.GetValueOrDefault(date);

    /// <summary>Where a date should be written: its own file if it is stored already, else its month's.</summary>
    public string TargetFileFor(DateOnly date, string menuRoot) => FileFor(date) ?? MonthFile(menuRoot, date);

    /// <summary><c>menu/2026/2026-12.yaml</c>.</summary>
    public static string MonthFile(string root, DateOnly date) =>
        Path.Combine(root, date.Year.ToString("D4", CultureInfo.InvariantCulture), $"{date:yyyy-MM}.yaml");

    /// <summary>
    /// Loads every file whose year intersects the range. A week spanning New Year
    /// touches two years, which is the whole reason this takes a range.
    /// </summary>
    public static MenuShardIndex Load(string menuRoot, DateOnly from, DateOnly to)
    {
        var years = Enumerable.Range(from.Year, to.Year - from.Year + 1).ToHashSet();
        return LoadFiles(menuRoot, c => years.Contains(c.Year));
    }

    /// <summary>Loads every menu file. Used for the title autocomplete and by tests.</summary>
    public static MenuShardIndex LoadAll(string menuRoot) => LoadFiles(menuRoot, _ => true);

    /// <summary>The year files (and hand-split shards) still waiting to be split into months.</summary>
    public static IEnumerable<string> YearFiles(string menuRoot) =>
        Candidates(menuRoot).Where(c => !c.Monthly).Select(c => c.Path);

    private static MenuShardIndex LoadFiles(string menuRoot, Func<Candidate, bool> include) =>
        new([.. Candidates(menuRoot)
            .Where(include)
            // Deterministic order so "which file wins" for a duplicate date is
            // stable across machines and runs: year files first, as the older.
            .OrderBy(c => c.Year)
            .ThenBy(c => c.Monthly)
            .ThenBy(c => c.Number)
            .Select(c => MenuYamlReader.Read(c.Path, File.ReadAllText(c.Path)))]);

    private sealed record Candidate(string Path, int Year, int Number, bool Monthly);

    private static IEnumerable<Candidate> Candidates(string menuRoot)
    {
        if (!Directory.Exists(menuRoot))
        {
            yield break;
        }

        foreach (var path in Directory.EnumerateFiles(menuRoot, "*.yaml"))
        {
            var match = ShardPattern().Match(Path.GetFileName(path));

            if (match.Success)
            {
                yield return new Candidate(
                    path,
                    int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture),
                    match.Groups["shard"].Success ? int.Parse(match.Groups["shard"].Value, CultureInfo.InvariantCulture) : 0,
                    Monthly: false);
            }
        }

        foreach (var folder in Directory.EnumerateDirectories(menuRoot))
        {
            if (!YearPattern().IsMatch(Path.GetFileName(folder)))
            {
                continue;
            }

            foreach (var path in Directory.EnumerateFiles(folder, "*.yaml"))
            {
                var match = MonthPattern().Match(Path.GetFileName(path));

                if (match.Success && match.Groups["year"].Value == Path.GetFileName(folder))
                {
                    yield return new Candidate(
                        path,
                        int.Parse(match.Groups["year"].Value, CultureInfo.InvariantCulture),
                        int.Parse(match.Groups["month"].Value, CultureInfo.InvariantCulture),
                        Monthly: true);
                }
            }
        }
    }

    /// <summary>Year files: 2026.yaml and hand-split 2026-1.yaml, at the menu root.</summary>
    [GeneratedRegex(@"^(?<year>\d{4})(?:-(?<shard>\d+))?\.ya?ml$", RegexOptions.IgnoreCase)]
    private static partial Regex ShardPattern();

    [GeneratedRegex(@"^\d{4}$")]
    private static partial Regex YearPattern();

    /// <summary>Month files: 2026/2026-12.yaml.</summary>
    [GeneratedRegex(@"^(?<year>\d{4})-(?<month>0[1-9]|1[0-2])\.ya?ml$", RegexOptions.IgnoreCase)]
    private static partial Regex MonthPattern();
}
