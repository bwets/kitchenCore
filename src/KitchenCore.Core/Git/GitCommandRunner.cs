using System.Diagnostics;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace KitchenCore.Core.Git;

public sealed record GitResult(int ExitCode, string StdOut, string StdErr)
{
    public bool Ok => ExitCode == 0;
    public string Output => StdOut.Trim();

    /// <summary>Both streams: git reports some failures (a rebase CONFLICT) on stdout.</summary>
    public string Message => string.Join('\n', new[] { StdErr.Trim(), StdOut.Trim() }.Where(s => s.Length > 0));
}

/// <summary>
/// Thin wrapper over the git CLI. Chosen over a managed library because what it
/// does is inspectable: every failure can be reproduced by pasting the same
/// command into a terminal -- which is why every failure is logged with the
/// command that produced it (secrets masked).
/// </summary>
public sealed class GitCommandRunner(ILogger<GitCommandRunner>? logger = null)
{
    private readonly ILogger _logger = logger ?? (ILogger)NullLogger.Instance;

    public async Task<GitResult> RunAsync(
        string workingDirectory,
        IEnumerable<string> arguments,
        CancellationToken cancellationToken = default)
    {
        var info = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        // The container runs as root over a data folder owned by whoever cloned
        // it on the host. Since 2.35.2 git refuses such a repository outright
        // ("detected dubious ownership"), and every command failed -- add, commit,
        // even rev-parse. The folder is ours by configuration; trust it. The
        // command line counts as protected config, so this is honoured.
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add("safe.directory=*");

        var args = arguments.ToList();

        foreach (var argument in args)
        {
            info.ArgumentList.Add(argument);
        }

        // Never let git stop for credentials: a prompt in a container hangs forever.
        info.Environment["GIT_TERMINAL_PROMPT"] = "0";

        // Nor for an SSH host key or passphrase, for the same reason.
        info.Environment["GIT_SSH_COMMAND"] = "ssh -o BatchMode=yes";

        using var process = Process.Start(info)
            ?? throw new InvalidOperationException("Unable to start git. Is it installed and on PATH?");

        var stdOut = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stdErr = process.StandardError.ReadToEndAsync(cancellationToken);

        await process.WaitForExitAsync(cancellationToken);

        var result = new GitResult(process.ExitCode, await stdOut, await stdErr);

        if (result.Ok)
        {
            _logger.LogDebug("git {Command} in {Directory}: ok", Describe(args), workingDirectory);
        }
        else
        {
            _logger.LogDebug(
                "git {Command} in {Directory} exited {ExitCode}: {Message}",
                Describe(args), workingDirectory, result.ExitCode, result.Message);
        }

        return result;
    }

    /// <summary>The command as it would be typed, with any credential masked.</summary>
    public static string Describe(IEnumerable<string> arguments) => string.Join(' ', arguments.Select(Mask));

    private static string Mask(string argument)
    {
        if (argument.Contains("extraheader", StringComparison.OrdinalIgnoreCase))
        {
            var equals = argument.IndexOf('=');
            return equals >= 0 ? argument[..(equals + 1)] + "***" : "***";
        }

        return argument.Contains(' ') ? $"\"{argument}\"" : argument;
    }
}
