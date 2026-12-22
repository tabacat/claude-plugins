namespace Aiflow.Core;

/// <summary>The name of a git branch as a value of the settings.</summary>
public static class BranchName
{
    private const string Forbidden = " ~^:?*[\\";

    /// <summary>
    /// The rules of <c>git check-ref-format --branch</c> without a git call; also refused is a lone <c>@</c>, which git
    /// expands to <c>HEAD</c>.
    /// </summary>
    public static bool IsValid(string? name)
    {
        if (string.IsNullOrEmpty(name) || name is "@" or "HEAD" || name[0] == '-' || name[^1] == '.'
            || name.StartsWith("@/", StringComparison.Ordinal)
            || name.Contains("..", StringComparison.Ordinal) || name.Contains("@{", StringComparison.Ordinal)
            || name.Any(c => c < ' ' || c == '\x7f' || Forbidden.Contains(c, StringComparison.Ordinal)))
        {
            return false;
        }

        // an empty part is a slash at an end or two slashes in a row
        return name.Split('/').All(part =>
            part.Length > 0 && part[0] != '.' && !part.EndsWith(".lock", StringComparison.Ordinal));
    }

    /// <summary>The full ref of a branch for a git command: it never means a tag, an option or another branch.</summary>
    public static string FullRef(string name) => "refs/heads/" + name;
}
