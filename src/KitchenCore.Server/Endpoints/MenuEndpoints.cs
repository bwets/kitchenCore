using KitchenCore.Core.Config;
using KitchenCore.Core.Menu;
using KitchenCore.Core.Git;
using KitchenCore.Server.Auth;
using KitchenCore.Shared;

namespace KitchenCore.Server.Endpoints;

public static class MenuEndpoints
{
    /// <summary>
    /// Reading and writing the menu. Routes mirror the UI: /api/menu matches /menu.
    /// </summary>
    public static IEndpointRouteBuilder MapMenuEndpoints(this IEndpointRouteBuilder app)
    {
        var menu = app.MapGroup("/api/menu");

        // A range rather than a week, because every view wants a different span:
        // one day for the home card, seven for the week, a month for the list.
        menu.MapGet("/range", (MenuStore store, VoteStore votes, DateOnly from, DateOnly to) =>
        {
            if (to < from)
            {
                return Results.BadRequest(new { error = "'to' must not be before 'from'." });
            }

            // A range is cheap to serve but not free to render; this also stops a
            // stray URL asking for a decade.
            if (to.DayNumber - from.DayNumber > 400)
            {
                return Results.BadRequest(new { error = "That range is too long; ask for at most 400 days." });
            }

            // A hand-edited votes file is reported where every other file problem is.
            var range = store.LoadRange(from, to);
            var voteIssues = votes.Issues();

            return Results.Ok(voteIssues.Count == 0 ? range : range with { Issues = [.. range.Issues, .. voteIssues] });
        }).RequireRole(Section.Menu, SectionRole.Viewer);

        menu.MapGet("/titles", (MenuStore store) => Results.Ok(store.KnownTitles()))
            .RequireRole(Section.Menu, SectionRole.Viewer);

        menu.MapPut("/entry", async (
            MenuStore store,
            AppConfigLoader config,
            GitSyncService sync,
            DeviceContext devices,
            UpsertEntryRequest request,
            HttpContext http) =>
        {
            // An article's list is a key config knows, or nothing (the weekly
            // list). A typo from a script is said, not filed under the week.
            if (Normalize(request.Entry, config.Current.Shopping.EffectiveLists) is not { } entry)
            {
                var keys = string.Join(", ", config.Current.Shopping.EffectiveLists.Select(l => l.Key));
                return Results.BadRequest(new { error = $"An article's list must be one of: {keys} (or left out for the weekly list)." });
            }

            var result = await store.UpsertAsync(
                request.Date,
                request.Slot,
                entry,
                request.EntryIndex,
                IfMatch(http),
                http.RequestAborted);

            Attribute(result.Success, sync, devices);
            return ToResult(result);
        }).RequireRole(Section.Menu, SectionRole.Editor);

        menu.MapDelete("/entry", async (
            MenuStore store,
            GitSyncService sync,
            DeviceContext devices,
            DateOnly date,
            string slot,
            HttpContext http,
            int entryIndex = 0) =>
        {
            var result = await store.DeleteAsync(date, slot, entryIndex, IfMatch(http), http.RequestAborted);

            Attribute(result.Success, sync, devices);
            return ToResult(result);
        }).RequireRole(Section.Menu, SectionRole.Editor);

        // Dropping on a free slot needs no question. Dropping on an occupied one
        // carries the answer the user gave: insert, shift right, or overwrite.
        menu.MapPost("/move", async (
            MenuStore store,
            GitSyncService sync,
            DeviceContext devices,
            MoveRequest request,
            HttpContext http) =>
        {
            var result = await store.MoveAsync(
                request.From.Date ?? default,
                request.From.Slot ?? string.Empty,
                request.From.EntryIndex,
                request.ToDate,
                request.ToSlot,
                request.Copy,
                request.Mode,
                IfMatch(http),
                http.RequestAborted);

            if (result.Conflict)
            {
                return Results.Problem(
                    title: "The menu changed since you loaded it.",
                    detail: result.Error,
                    statusCode: StatusCodes.Status412PreconditionFailed);
            }

            if (!result.Success)
            {
                return Results.BadRequest(new { error = result.Error });
            }

            Attribute(result.Success, sync, devices);
            return Results.Ok(new { version = result.Version, steps = result.Steps });
        }).RequireRole(Section.Menu, SectionRole.Editor);

        // Starting to edit fills in who is eating from the usual rhythm, from
        // today on: the past is history, and history is not rewritten by default.
        menu.MapPost("/default-eaters", async (
            MenuStore store,
            GitSyncService sync,
            DeviceContext devices,
            AppConfigLoader config,
            DateRangeRequest request,
            HttpContext http) =>
        {
            var today = DateOnly.FromDateTime(DateTime.Now);
            var from = request.From < today ? today : request.From;

            if (request.To.DayNumber - from.DayNumber > 400)
            {
                return Results.BadRequest(new { error = "That range is too long; ask for at most 400 days." });
            }

            var result = await store.ApplyDefaultEatersAsync(from, request.To, config.Current.DefaultEaters ?? [], http.RequestAborted);

            if (!result.Success)
            {
                return Results.BadRequest(new { error = result.Error });
            }

            Attribute(true, sync, devices);
            return Results.Ok(new { version = result.Version });
        }).RequireRole(Section.Menu, SectionRole.Editor);

        // What a shift-right would cascade, so the dialog can show it before the
        // user commits to moving three other meals.
        menu.MapPost("/move/preview", (MenuStore store, MoveRequest request) =>
        {
            var preview = store.PreviewMove(
                request.From.Date ?? default,
                request.From.Slot ?? string.Empty,
                request.From.EntryIndex,
                request.ToDate,
                request.ToSlot);

            return Results.Ok(preview);
        }).RequireRole(Section.Menu, SectionRole.Editor);

        MapVotes(menu);

        // Undated requests: "someone would like lasagne, no particular day".
        var backlog = app.MapGroup("/api/menu/requests");

        backlog.MapGet("/", (RequestStore store) => Results.Ok(store.List()))
            .RequireRole(Section.Menu, SectionRole.Viewer);

        backlog.MapPost("/", async (
            RequestStore store,
            GitSyncService sync,
            DeviceContext devices,
            NewRequest request,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(request.Title))
            {
                return Results.BadRequest(new { error = "A title is required." });
            }

            // Attributed to the device that asked, so an editor knows who wants it.
            await store.AddAsync(request.Title, request.Notes, devices.Current.Name, cancellationToken);
            Attribute(true, sync, devices);
            return Results.Ok();
        }).RequireRole(Section.Menu, SectionRole.Requestor);

        // Scheduling a request turns it into a real entry and removes it here.
        // An occupied slot is answered the same way as any drop -- insert, shift
        // right or overwrite -- and without an answer the request stays put.
        backlog.MapPost("/schedule", async (
            RequestStore store,
            MenuStore menu,
            GitSyncService sync,
            DeviceContext devices,
            AppConfigLoader config,
            ScheduleRequest request,
            HttpContext http) =>
        {
            var taken = await store.TakeAsync(request.Ordinal, request.Title, http.RequestAborted);

            if (taken is null)
            {
                return Results.NotFound(new { error = "That request is no longer there." });
            }

            var result = await menu.PlaceAsync(
                new MenuEntry
                {
                    Title = taken.Title,
                    Notes = taken.Notes,
                    RequestedBy = taken.By,
                    Status = EntryStatus.Requested,

                    // A new meal starts with the usual people for that slot and day.
                    Eaters = EaterDefaults.For(config.Current.DefaultEaters ?? [], request.Date, request.Slot),
                },
                request.Date,
                request.Slot,
                request.Mode,
                IfMatch(http),
                http.RequestAborted);

            if (!result.Success)
            {
                // Taken first so two editors cannot both schedule it; put back if
                // the menu write did not happen, so nobody's request is lost.
                await store.RestoreAsync(request.Ordinal, taken, CancellationToken.None);

                return result.Conflict
                    ? Results.Problem(
                        title: "The menu changed since you loaded it.",
                        detail: result.Error,
                        statusCode: StatusCodes.Status412PreconditionFailed)
                    : Results.BadRequest(new { error = result.Error });
            }

            Attribute(true, sync, devices);
            return Results.Ok(new { version = result.Version, steps = result.Steps });
        }).RequireRole(Section.Menu, SectionRole.Editor);

        // What a shift-right would cascade if a request landed here.
        backlog.MapPost("/schedule/preview", (MenuStore menu, ScheduleRequest request) =>
            Results.Ok(menu.PreviewPlace(request.Date, request.Slot)))
            .RequireRole(Section.Menu, SectionRole.Editor);

        backlog.MapDelete("/{ordinal:int}", async (
            RequestStore store,
            GitSyncService sync,
            DeviceContext devices,
            int ordinal,
            string title,
            CancellationToken cancellationToken) =>
        {
            if (await store.TakeAsync(ordinal, title, cancellationToken) is null)
            {
                return Results.NotFound();
            }

            Attribute(true, sync, devices);
            return Results.Ok();
        }).RequireRole(Section.Menu, SectionRole.Editor);

        return app;
    }

    /// <summary>
    /// 1 to 5 stars per dish. Any approved device may vote, viewers included, as
    /// often as it likes: anonymity matters more here than a tamper-proof count.
    ///
    /// Nothing about the device is used past the role check -- not stored, not
    /// logged, not in the commit, which <see cref="GitSyncService.NotifyAnonymous"/>
    /// makes under a neutral name. Who voted is only what the voter chose to say.
    /// </summary>
    private static void MapVotes(RouteGroupBuilder menu)
    {
        menu.MapGet("/votes", (VoteStore votes, string? title) => Results.Ok(votes.Ratings(title)))
            .RequireRole(Section.Menu, SectionRole.Viewer);

        // The lunch votes page: every lunch dish worth rating, with its rating.
        menu.MapGet("/votes/lunch-dishes", (LunchDishesView lunches, TimeProvider time) =>
                Results.Ok(lunches.List(DateOnly.FromDateTime(time.GetLocalNow().DateTime))))
            .RequireRole(Section.Menu, SectionRole.Viewer);

        menu.MapPost("/votes", async (
            VoteStore votes,
            GitSyncService sync,
            TimeProvider time,
            NewVote request,
            CancellationToken cancellationToken) =>
        {
            var (vote, error) = votes.Validate(request);

            if (vote is null)
            {
                return Results.BadRequest(new { error });
            }

            var result = await votes.AddAsync(vote, DateOnly.FromDateTime(time.GetLocalNow().DateTime), cancellationToken);

            if (!result.Success)
            {
                return Results.Problem(
                    title: "The vote could not be saved.",
                    detail: result.Error,
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            sync.NotifyAnonymous();
            return Results.Ok(votes.Ratings(vote.Title).FirstOrDefault());
        }).RequireRole(Section.Menu, SectionRole.Viewer);

        // A person taking back their rating of a dish (every date, loose title).
        // Only the device tied to that person may, or an admin: the device is
        // looked at for that check and nothing else -- the commit is still the
        // neutral one, and nothing about it is written down.
        menu.MapDelete("/votes", async (
            VoteStore votes,
            GitSyncService sync,
            DeviceContext devices,
            AppConfigLoader config,
            string title,
            string by,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return Results.BadRequest(new { error = "A dish title is required." });
            }

            if (!DevicePersons.TryNormalize(config.Current.People, by, out var person) || person is null || DevicePersons.IsAnonymous(person))
            {
                return Results.BadRequest(new { error = "'by' must be one of the configured people." });
            }

            var identity = devices.Current;

            if (!identity.Admin && !string.Equals(identity.Person, person, StringComparison.OrdinalIgnoreCase))
            {
                return Results.Problem(
                    title: "Only that person's device, or an admin, can remove their vote.",
                    statusCode: StatusCodes.Status403Forbidden);
            }

            var result = await votes.RemoveNamedAsync(title, person, cancellationToken);

            if (!result.Success)
            {
                return Results.Problem(
                    title: "The vote could not be removed.",
                    detail: result.Error,
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            if (result.Removed == 0)
            {
                return Results.NotFound(new { error = "That person has no vote for this dish." });
            }

            sync.NotifyAnonymous();
            return Results.Ok(RatingOrEmpty(votes, title));
        }).RequireRole(Section.Menu, SectionRole.Viewer);

        // An admin looking at a dish's anonymous votes, to remove one.
        menu.MapGet("/votes/anonymous", (VoteStore votes, string title) =>
                string.IsNullOrWhiteSpace(title)
                    ? Results.BadRequest(new { error = "A dish title is required." })
                    : Results.Ok(votes.AnonymousVotes(title)))
            .RequireRole(Section.Menu, SectionRole.Viewer)
            .RequireAdmin();

        // Votes have no ids: the ordinal from the list above, guarded by the dish,
        // the stars and the day. A stale guard removes nothing (404).
        menu.MapDelete("/votes/anonymous/{ordinal:int}", async (
            VoteStore votes,
            GitSyncService sync,
            int ordinal,
            string title,
            int stars,
            DateOnly? at,
            CancellationToken cancellationToken) =>
        {
            if (string.IsNullOrWhiteSpace(title))
            {
                return Results.BadRequest(new { error = "A dish title is required." });
            }

            var result = await votes.RemoveAnonymousAsync(ordinal, title, stars, at, cancellationToken);

            if (!result.Success)
            {
                return Results.Problem(
                    title: "The vote could not be removed.",
                    detail: result.Error,
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            if (result.Removed == 0)
            {
                return Results.NotFound(new { error = "That vote is no longer there; reload the list." });
            }

            sync.NotifyAnonymous();
            return Results.Ok(RatingOrEmpty(votes, title));
        }).RequireRole(Section.Menu, SectionRole.Viewer)
          .RequireAdmin();
    }

    /// <summary>The dish's rating after a removal; all zeros once no vote is left.</summary>
    private static DishRating RatingOrEmpty(VoteStore votes, string title) =>
        votes.Ratings(title).FirstOrDefault() ?? new DishRating { Title = title.Trim(), Key = DishTitles.Key(title) };

    /// <summary>
    /// What a client may leave out or send loosely: a null list, an article with
    /// no title. The writer would skip the latter; the former would not reach it.
    /// An article's list is stored as config spells it, and not at all for the
    /// weekly list. Null when an article names a list config does not have.
    /// </summary>
    private static MenuEntry? Normalize(MenuEntry entry, IReadOnlyList<ShoppingListDefinition> lists)
    {
        var articles = new List<MenuArticle>();

        foreach (var article in (entry.Articles ?? []).Where(a => a is not null && !string.IsNullOrWhiteSpace(a.Title)))
        {
            if (!MenuArticleLists.TryNormalize(lists, article.List, out var list))
            {
                return null;
            }

            articles.Add(new MenuArticle
            {
                Title = article.Title.Trim(),
                Url = string.IsNullOrWhiteSpace(article.Url) ? null : article.Url.Trim(),
                Quantity = string.IsNullOrWhiteSpace(article.Quantity) ? null : article.Quantity.Trim(),
                List = list,
            });
        }

        return entry with
        {
            Links = entry.Links ?? [],
            Eaters = entry.Eaters ?? [],
            Articles = articles,
        };
    }

    /// <summary>
    /// Tells the sync service who to name in the commit. Each commit carries one
    /// person's edits, which is the whole reason the debounce flushes when the
    /// acting user changes.
    /// </summary>
    private static void Attribute(bool changed, GitSyncService sync, DeviceContext devices)
    {
        if (changed)
        {
            sync.Notify(devices.Current.Name);
        }
    }

    /// <summary>The version the client last saw, for optimistic concurrency.</summary>
    private static string? IfMatch(HttpContext http) =>
        http.Request.Headers.IfMatch.FirstOrDefault()?.Trim('"');

    private static IResult ToResult(MenuWriteResult result) => result switch
    {
        { Success: true } => Results.Ok(new { version = result.Version }),

        // 412 rather than 409: the client sent If-Match and the precondition failed.
        { Conflict: true } => Results.Problem(
            title: "The menu changed since you loaded it.",
            detail: result.Error,
            statusCode: StatusCodes.Status412PreconditionFailed),

        _ => Results.Problem(
            title: "The menu could not be saved.",
            detail: result.Error,
            statusCode: StatusCodes.Status500InternalServerError),
    };
}

/// <summary>Body of PUT /api/menu/entry.</summary>
public sealed record UpsertEntryRequest
{
    public required DateOnly Date { get; init; }

    public required string Slot { get; init; }

    public required MenuEntry Entry { get; init; }

    /// <summary>Which entry to replace when the slot holds several; appends past the end.</summary>
    public int EntryIndex { get; init; }
}

/// <summary>Body of POST /api/menu/default-eaters.</summary>
public sealed record DateRangeRequest
{
    public required DateOnly From { get; init; }

    public required DateOnly To { get; init; }
}

/// <summary>Body of POST /api/menu/requests.</summary>
public sealed record NewRequest
{
    public required string Title { get; init; }

    public string? Notes { get; init; }
}

/// <summary>Body of POST /api/menu/requests/schedule.</summary>
public sealed record ScheduleRequest
{
    public required int Ordinal { get; init; }

    /// <summary>Guards against the list having shifted, since requests have no ids.</summary>
    public required string Title { get; init; }

    public required DateOnly Date { get; init; }

    public required string Slot { get; init; }

    /// <summary>The answer to "that slot is taken"; required only when it is.</summary>
    public DropMode? Mode { get; init; }
}
