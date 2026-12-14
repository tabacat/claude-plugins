using Aiflow.Core;

namespace Aiflow;

/// <summary>Argument dispatch of <c>aiflow</c>. Only <c>--version</c> and <c>up --hub</c> are ported so far.</summary>
public static class Cli
{
    public const string Usage = "usage: aiflow [-h] [--version] <command> ...";

    /// <summary>Runs one command line and returns the exit code.</summary>
    /// <param name="runHub">Starts the hub with the host arguments; returns the exit code.</param>
    public static int Run(IReadOnlyList<string> args, TextWriter stdout, TextWriter stderr, Func<string[], int> runHub)
    {
        if (args.Count == 0)
        {
            // As argparse with a required sub-command.
            stderr.WriteLine(Usage);
            stderr.WriteLine("aiflow: error: the following arguments are required: cmd");
            return 2;
        }

        switch (args[0])
        {
            case "--version":
                stdout.WriteLine($"aiflow {BuildInfo.Current}");
                return 0;
            case "-h" or "--help":
                stdout.WriteLine(Usage);
                return 0;
            case "up":
                return Up(args.Skip(1).ToList(), stderr, runHub);
            case "review-plan":
                return Aiflow.Queue.Review.PlanReview.Main(args.Skip(1).ToList(), stdout, stderr);
            case "review":
                return Aiflow.Queue.Review.ReviewRound.Main(args.Skip(1).ToList(), stdout, stderr);
            case "setup-worktree" or "after-merge" or "drop-worktree":
                return Errors(stderr, () => WorktreeCommands.Command(args[0], args.Skip(1).ToList(), ProjectRoot, stdout, stderr));
            default:
                return NotPorted($"aiflow {args[0]}", stderr);
        }
    }

    /// <summary>
    /// <c>up --hub [--foreground] [host args…]</c> runs the hub in the foreground; the other arguments go to the
    /// ASP.NET Core host. <c>up</c> without <c>--hub</c> is the local service: not ported yet.
    /// </summary>
    private static int Up(List<string> args, TextWriter stderr, Func<string[], int> runHub)
    {
        var hub = false;
        var hostArgs = new List<string>();
        foreach (var arg in args)
        {
            switch (arg)
            {
                case "--hub":
                    hub = true;
                    break;
                case "--foreground":
                    // The hub always runs in the foreground.
                    break;
                default:
                    hostArgs.Add(arg);
                    break;
            }
        }

        return hub ? runHub([.. hostArgs]) : NotPorted("aiflow up", stderr);
    }

    /// <summary>The project of a command: the repository of the current folder (<c>repo_root</c>).</summary>
    private static string ProjectRoot()
    {
        try
        {
            return ProcessRunner.RepoRoot();
        }
        catch (AiflowError)
        {
            throw new AiflowError(Lang.L("запустите aiflow внутри git-репозитория", "run aiflow inside a git repository"));
        }
    }

    /// <summary>A command that fails with an <see cref="AiflowError"/>: the message goes to stderr and the code is 1.</summary>
    private static int Errors(TextWriter stderr, Func<int> command)
    {
        try
        {
            return command();
        }
        catch (AiflowError e)
        {
            stderr.WriteLine($"aiflow: {e.Message}");
            return 1;
        }
    }

    private static int NotPorted(string command, TextWriter stderr)
    {
        stderr.WriteLine(Lang.L(
            $"«{command}» ещё не перенесена в .NET: запускайте Python-версию aiflow",
            $"\"{command}\" is not ported to .NET yet: run the Python version of aiflow"));
        return 1;
    }
}
