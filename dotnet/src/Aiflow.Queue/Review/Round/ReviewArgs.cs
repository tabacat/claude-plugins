using System.Globalization;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>The arguments of <c>aiflow review --pr N</c>.</summary>
internal static class ReviewArgs
{
    private const string Usage = "usage: aiflow review [-h] --pr PR";

    /// <summary>The number of <c>--pr N</c>; null after an error or <c>-h</c> (already written).</summary>
    public static long? Parse(IReadOnlyList<string> argv, TextWriter stdout, TextWriter stderr)
    {
        long? pr = null;
        for (var i = 0; i < argv.Count; i++)
        {
            var arg = argv[i];
            if (arg is "-h" or "--help")
            {
                stdout.WriteLine(Usage);
                stdout.WriteLine();
                stdout.WriteLine(Lang.L("Один раунд AI-ревью pull request'а", "One AI review round of a pull request"));
                stdout.WriteLine();
                stdout.WriteLine("options:");
                stdout.WriteLine("  -h, --help  show this help message and exit");
                stdout.WriteLine("  --pr PR");
                return null;
            }

            string? value;
            if (arg == "--pr")
            {
                if (i + 1 >= argv.Count || argv[i + 1].StartsWith('-') && !long.TryParse(argv[i + 1], CultureInfo.InvariantCulture, out _))
                {
                    return Error(stderr, "argument --pr: expected one argument");
                }

                value = argv[++i];
            }
            else if (arg.StartsWith("--pr=", StringComparison.Ordinal))
            {
                value = arg["--pr=".Length..];
            }
            else
            {
                return Error(stderr, "unrecognized arguments: " + string.Join(' ', argv.Skip(i)));
            }

            if (!long.TryParse(value.Trim().Replace("_", string.Empty, StringComparison.Ordinal), NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture, out var number))
            {
                return Error(stderr, $"argument --pr: invalid int value: {TextTools.Quoted(value)}");
            }

            pr = number;
        }

        return pr ?? Error(stderr, "the following arguments are required: --pr");
    }

    private static long? Error(TextWriter stderr, string message)
    {
        stderr.WriteLine(Usage);
        stderr.WriteLine($"aiflow review: error: {message}");
        return null;
    }
}
