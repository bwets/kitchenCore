using System.Collections.Concurrent;
using KitchenCore.Core.Config;
using KitchenCore.Shared;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace KitchenCore.Core.Git;

/// <summary>What the sync is doing, for the header badge and the admin page.</summary>
public sealed record SyncState
{
    public bool Enabled { get; init; }

    /// <summary>Edits waiting to be committed.</summary>
    public int Pending { get; init; }

    public DateTimeOffset? LastSync { get; init; }

    /// <summary>Set when sync has stopped and needs a person. Auto-sync stays off until resolved.</summary>
    public string? Conflict { get; init; }

    public string? LastError { get; init; }
}

/// <summary>
/// Commits and pushes the data folder.
///
/// One background queue does every git operation, in order: concurrent git
/// commands in one repository fight over the index lock, and the failures are
/// intermittent and confusing.
///
/// Changes are debounced so a burst of edits becomes one commit, but the debounce
/// is flushed immediately when the acting user changes. Attribution is the whole
/// point of committing per user -- a commit covering two people's edits would
/// name the wrong one.
///
/// On conflict the service stops rather than guessing. A menu is not worth an
/// automatic merge that silently discards what somebody planned. Anything else
/// that fails -- the network, credentials -- is logged and retried.
/// </summary>
public sealed class GitSyncService(
    KitchenPaths paths,
    AppConfigLoader config,
    GitRepositoryDetector detector,
    GitCommandRunner runner,
    ILogger<GitSyncService> logger) : BackgroundService
{
    private static readonly TimeSpan Debounce = TimeSpan.FromSeconds(15);

    /// <summary>
    /// How soon a failed sync is tried again with no new edit to prompt it. Without
    /// this, a commit that failed to push sat on the server until somebody happened
    /// to change the menu again.
    /// </summary>
    private static readonly TimeSpan RetryAfter = TimeSpan.FromMinutes(5);

    private readonly ConcurrentQueue<string> _pending = new();
    private readonly SemaphoreSlim _signal = new(0);
    private string? _pendingUser;
    private DateTimeOffset _firstChange;
    private DateTimeOffset? _retryAt;
    private string? _retryUser;

    public SyncState State { get; private set; } = new();

    /// <summary>
    /// Who the vote commits are by. Not a device, not a person: a vote must never
    /// end up in a commit that names who cast it.
    /// </summary>
    public const string VotesAuthor = "KitchenCore votes";

    /// <summary>Stands in the queue for a vote; never used as a name.</summary>
    private const string AnonymousChange = "\0vote";

    /// <summary>The votes file, relative to the data root, as git spells paths.</summary>
    private string VotesPath => Path.GetRelativePath(paths.DataRoot, paths.VotesFile).Replace('\\', '/');

    /// <summary>
    /// Records that somebody voted, without saying who. Unlike <see cref="Notify"/>
    /// it neither names anybody nor flushes anybody else's edits: votes are
    /// committed on their own, under <see cref="VotesAuthor"/>, whoever else's
    /// changes are waiting.
    /// </summary>
    public void NotifyAnonymous()
    {
        if (_pending.IsEmpty)
        {
            _firstChange = DateTimeOffset.UtcNow;
        }

        _pending.Enqueue(AnonymousChange);
        State = State with { Pending = _pending.Count };
    }

    /// <summary>
    /// Records that a user changed something. Flushes at once if the user changed,
    /// so a commit never covers two people.
    /// </summary>
    public void Notify(string user)
    {
        var name = string.IsNullOrWhiteSpace(user) ? "someone" : user.Trim();

        if (_pendingUser is not null && !string.Equals(_pendingUser, name, StringComparison.Ordinal))
        {
            // A different person is editing: commit what is queued under the first
            // person's name before mixing the two together.
            _signal.Release();
        }

        if (_pending.IsEmpty)
        {
            _firstChange = DateTimeOffset.UtcNow;
        }

        _pendingUser = name;
        _pending.Enqueue(name);

        State = State with { Pending = _pending.Count };
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var status = await detector.GetStatusAsync(stoppingToken);

        if (!status.Enabled)
        {
            // Not a repository: the whole subsystem stays inert rather than
            // polling a folder that will never be synced.
            logger.LogInformation("Git sync is off: {Reason} ({Root}).", status.Reason, paths.DataRoot);
            State = new SyncState { Enabled = false };
            return;
        }

        var hasToken = config.Current.Git.Token is { Length: > 0 };

        logger.LogInformation(
            "Git sync is on for {Root}: branch {Branch}, remote {Remote}, token {Token}.",
            paths.DataRoot,
            status.Branch ?? "(unknown)",
            status.RemoteUrl ?? "(none)",
            hasToken ? "set" : "not set");

        if (status.RemoteUrl is { } url && !IsHttps(url) && !hasToken)
        {
            logger.LogWarning(
                "The remote {Remote} uses SSH and no token is set. A container usually has no SSH key, so pushes " +
                "will fail. Set KITCHENCORE_GIT__TOKEN to a GitHub token with contents:write on the repository.",
                url);
        }

        State = new SyncState { Enabled = true };

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await WaitForWorkAsync(stoppingToken);

                if (State.Conflict is not null)
                {
                    continue;
                }

                if (_pending.IsEmpty)
                {
                    if (_retryAt is { } retryAt && DateTimeOffset.UtcNow >= retryAt)
                    {
                        logger.LogInformation("Retrying the git sync that failed earlier.");
                        _pendingUser ??= _retryUser;
                        await SyncOnceAsync(stoppingToken);
                    }

                    continue;
                }

                await SyncOnceAsync(stoppingToken);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                // A failing sync must never take the app down with it.
                logger.LogError(ex, "Git sync failed.");
                State = State with { LastError = ex.Message };
            }
        }
    }

    private async Task WaitForWorkAsync(CancellationToken stoppingToken)
    {
        // Either the debounce expires, or a user change forces a flush.
        await _signal.WaitAsync(Debounce, stoppingToken);

        var waited = DateTimeOffset.UtcNow - _firstChange;

        if (!_pending.IsEmpty && waited < Debounce)
        {
            await Task.Delay(Debounce - waited, stoppingToken);
        }
    }

    /// <summary>
    /// Commits whatever is queued and pushes it, once, now.
    ///
    /// Public so the push path can be tested against a real repository and a real
    /// bare remote. It had no coverage, and the case it got wrong -- a remote
    /// with no commits yet -- is the one every new family repo starts in.
    /// </summary>
    public async Task SyncOnceAsync(CancellationToken cancellationToken)
    {
        var user = Drain();
        var root = paths.DataRoot;

        try
        {
            if (await CommitAsync(root, user, cancellationToken) && await PushAsync(root, cancellationToken))
            {
                _retryAt = null;
                _retryUser = null;
                State = State with { Pending = 0, LastSync = DateTimeOffset.UtcNow, LastError = null };
                return;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Fail("Git sync failed unexpectedly.", ex.Message, ex);
        }

        if (State.Conflict is null)
        {
            // Try again later on its own: the edits are on disk (and perhaps
            // committed), they just have not left the machine.
            _retryAt = DateTimeOffset.UtcNow + RetryAfter;
            _retryUser = user;
        }
    }

    /// <summary>Commits whatever changed. True when nothing is left uncommitted.</summary>
    private async Task<bool> CommitAsync(string root, string user, CancellationToken cancellationToken)
    {
        // The votes first, alone and under no one's name. Then everything else
        // with the votes file excluded, so a vote cast while somebody was editing
        // can never be swept into the commit that names them.
        if (!await CommitVotesAsync(root, cancellationToken))
        {
            return false;
        }

        // Scoped to the data folder: the repository may hold other things, and
        // this service has no business committing them.
        var add = await runner.RunAsync(root, ["add", "--", ".", $":(exclude){VotesPath}"], cancellationToken);

        if (!add.Ok)
        {
            Fail("git add failed.", add.Message);
            return false;
        }

        var staged = await runner.RunAsync(root, ["diff", "--cached", "--quiet"], cancellationToken);

        if (staged.Ok)
        {
            // Nothing new to commit -- but carry on to the push regardless: an
            // earlier commit may still be waiting to leave. Returning here is how
            // unpushed commits used to stay on the server for good.
            logger.LogDebug("Nothing new to commit in {Root}.", root);
            return true;
        }

        var git = config.Current.Git;

        var commit = await runner.RunAsync(root,
        [
            "-c", $"user.name={git.CommitterName}",
            "-c", $"user.email={git.CommitterEmail}",
            "commit",
            "-m", $"Menu changes by {user}",
            "--author", $"{user} <{git.CommitterEmail}>",
        ], cancellationToken);

        if (!commit.Ok)
        {
            Fail("git commit failed.", commit.Message);
            return false;
        }

        logger.LogInformation("Committed menu changes by {User}.", user);
        return true;
    }

    /// <summary>
    /// Commits the votes file, if it changed, on its own: the path is given to
    /// the commit, so nothing else staged can come along, and the author is
    /// <see cref="VotesAuthor"/>. The log line names nobody either.
    /// </summary>
    private async Task<bool> CommitVotesAsync(string root, CancellationToken cancellationToken)
    {
        var path = VotesPath;

        if (!File.Exists(paths.VotesFile))
        {
            // Never created, or deleted by hand; a tracked file that went is
            // still a change to commit.
            var tracked = await runner.RunAsync(root, ["ls-files", "--", path], cancellationToken);

            if (!tracked.Ok || tracked.Output.Length == 0)
            {
                return true;
            }
        }

        var add = await runner.RunAsync(root, ["add", "--", path], cancellationToken);

        if (!add.Ok)
        {
            Fail("git add of the votes failed.", add.Message);
            return false;
        }

        var staged = await runner.RunAsync(root, ["diff", "--cached", "--quiet", "--", path], cancellationToken);

        if (staged.Ok)
        {
            return true;
        }

        var git = config.Current.Git;

        var commit = await runner.RunAsync(root,
        [
            "-c", $"user.name={git.CommitterName}",
            "-c", $"user.email={git.CommitterEmail}",
            "commit",
            "-m", "Dish votes",
            "--author", $"{VotesAuthor} <{git.CommitterEmail}>",
            "--", path,
        ], cancellationToken);

        if (!commit.Ok)
        {
            Fail("git commit of the votes failed.", commit.Message);
            return false;
        }

        logger.LogInformation("Committed dish votes.");
        return true;
    }

    /// <summary>Pulls (rebasing) and pushes. True when the remote has everything.</summary>
    private async Task<bool> PushAsync(string root, CancellationToken cancellationToken)
    {
        // Fresh, not cached: a repository with no commits has no branch until now.
        detector.Invalidate();
        var status = await detector.GetStatusAsync(cancellationToken);

        if (status.RemoteUrl is null)
        {
            // A local-only repository is a perfectly good outcome: the history is
            // being kept, there is just nowhere to send it.
            return true;
        }

        var auth = AuthArguments(status.RemoteUrl);

        // A brand-new remote has no branch to rebase onto, and asking git to pull
        // from one fails with "no such ref was fetched" -- which is not a
        // conflict, it is simply the very first push. Reported as a conflict,
        // sync stopped before the family's menu had ever left the machine.
        var branch = status.Branch;
        var upstream = branch is { Length: > 0 }
            ? await runner.RunAsync(root, [.. auth, "ls-remote", "--heads", "origin", branch], cancellationToken)
            : null;

        if (upstream is { Ok: false })
        {
            Fail($"Could not reach the remote {status.RemoteUrl}.", upstream.Message);
            return false;
        }

        if (upstream is { Ok: true, Output.Length: 0 })
        {
            // -u as well, so the branch is tracked from here on and every later
            // push is a plain one.
            var first = await runner.RunAsync(root, [.. auth, "push", "-u", "origin", branch!], cancellationToken);

            if (!first.Ok)
            {
                Fail("git push (first push of the branch) failed.", first.Message);
                return false;
            }

            logger.LogInformation("Pushed {Branch} to {Remote} for the first time.", branch, status.RemoteUrl);
            return true;
        }

        // Rebase rather than merge, so the history stays a readable list of
        // "who changed the menu when" instead of a thicket of merge commits.
        var pull = await runner.RunAsync(root, [.. auth, "pull", "--rebase", "--autostash"], cancellationToken);

        if (!pull.Ok)
        {
            var conflict = IsConflict(pull.Message);
            await runner.RunAsync(root, ["rebase", "--abort"], cancellationToken);

            if (!conflict)
            {
                // Network, credentials, a stale lock: worth retrying, not worth
                // stopping sync for until a person steps in.
                Fail("git pull failed.", pull.Message);
                return false;
            }

            State = State with
            {
                Conflict = "The menu could not be rebased onto the remote. Sync has stopped; resolve it by hand.",
                LastError = pull.Message,
            };

            logger.LogWarning("Git rebase hit a conflict; automatic sync is paused until resolved. {Error}", pull.Message);
            return false;
        }

        var push = await runner.RunAsync(root, [.. auth, "push"], cancellationToken);

        if (!push.Ok)
        {
            Fail("git push failed.", push.Message);
            return false;
        }

        if (!push.Message.Contains("Everything up-to-date", StringComparison.Ordinal))
        {
            logger.LogInformation("Pushed to {Remote}.", status.RemoteUrl);
        }

        return true;
    }

    /// <summary>
    /// Arguments that let git authenticate to GitHub with the configured token.
    ///
    /// The token used to be read from config and then never handed to git, so
    /// every push depended on credentials the container does not have. An SSH
    /// remote (git@github.com:owner/repo) is rewritten to HTTPS for the call,
    /// since the token is an HTTPS credential and a container has no SSH key.
    /// Nothing is written to the repository's config, and the runner masks the
    /// header in its logs.
    /// </summary>
    internal string[] AuthArguments(string remoteUrl)
    {
        var token = config.Current.Git.Token;

        if (string.IsNullOrWhiteSpace(token) || !remoteUrl.Contains("github.com", StringComparison.OrdinalIgnoreCase))
        {
            return [];
        }

        var basic = Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes($"x-access-token:{token.Trim()}"));

        return
        [
            "-c", "credential.helper=",
            "-c", "url.https://github.com/.insteadOf=git@github.com:",
            "-c", "url.https://github.com/.insteadOf=ssh://git@github.com/",
            "-c", $"http.https://github.com/.extraheader=AUTHORIZATION: basic {basic}",
        ];
    }

    private static bool IsHttps(string url) => url.StartsWith("https://", StringComparison.OrdinalIgnoreCase);

    private static bool IsConflict(string message) =>
        message.Contains("CONFLICT", StringComparison.Ordinal) ||
        message.Contains("could not apply", StringComparison.OrdinalIgnoreCase);

    private void Fail(string what, string message, Exception? ex = null)
    {
        State = State with { LastError = message };
        logger.LogWarning(ex, "{What} Retrying in {Minutes} minutes. git said: {Error}", what, RetryAfter.TotalMinutes, message);
    }

    /// <summary>Empties the queue, returning who to attribute the commit to.</summary>
    private string Drain()
    {
        var user = _pendingUser ?? "someone";

        while (_pending.TryDequeue(out _))
        {
        }

        _pendingUser = null;
        State = State with { Pending = 0 };

        return user;
    }

    /// <summary>Clears a conflict once a person has sorted the repository out.</summary>
    public void Resume() => State = State with { Conflict = null, LastError = null };
}
