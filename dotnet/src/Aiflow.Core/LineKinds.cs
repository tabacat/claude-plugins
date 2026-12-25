using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>The lines that a PR changes in one file; <paramref name="Path"/> is the new path of a renamed file.</summary>
public readonly record struct FileLines(string Path, long Added, long Deleted);

/// <summary>
/// The changed lines of a PR by the kind of the file: code, tests, documentation and other. The kind comes from the path
/// only; the block with the numbers stands at the top of the PR description.
/// </summary>
public static partial class LineKinds
{
    public const string Code = "code";

    public const string Tests = "tests";

    public const string Docs = "docs";

    /// <summary>Lock files, generated files, snapshots, vendored code, images, and what the file list does not cover.</summary>
    public const string Other = "other";

    public const string BlockStart = "<!-- aiflow:lines -->";

    public const string BlockEnd = "<!-- /aiflow:lines -->";

    public static IReadOnlyList<string> All { get; } = [Code, Tests, Docs, Other];

    /// <summary>The kind of a file by its path (with <c>\</c> or <c>/</c>); the first rule that fits wins.</summary>
    public static string Of(string path)
    {
        path = path.Replace('\\', '/');
        return OtherRegex().IsMatch(path) ? Other
            : TestFolderRegex().IsMatch(path) || TestFileRegex().IsMatch(path) || TestTypeRegex().IsMatch(path) ? Tests
            : DocsRegex().IsMatch(path) ? Docs
            : Code;
    }

    /// <summary>
    /// {kind: {added, deleted}} of a PR with these totals. The totals are GitHub's own; the lines that
    /// <paramref name="files"/> does not have (GitHub lists at most 3000 files) are <see cref="Other"/>.
    /// </summary>
    public static JsonObject Split(IEnumerable<FileLines> files, long additions, long deletions)
    {
        var sums = All.ToDictionary(k => k, _ => (Added: 0L, Deleted: 0L), StringComparer.Ordinal);
        foreach (var f in files)
        {
            var kind = Of(f.Path);
            sums[kind] = (sums[kind].Added + f.Added, sums[kind].Deleted + f.Deleted);
            additions -= f.Added;
            deletions -= f.Deleted;
        }

        sums[Other] = (sums[Other].Added + Math.Max(0, additions), sums[Other].Deleted + Math.Max(0, deletions));
        var output = new JsonObject();
        foreach (var kind in All)
        {
            output[kind] = new JsonObject { ["added"] = sums[kind].Added, ["deleted"] = sums[kind].Deleted };
        }

        return output;
    }

    /// <summary>The block of a PR description for the numbers of <see cref="Split"/>.</summary>
    public static string Block(JsonObject kinds)
    {
        long Number(string kind, string part) => JsonRead.Int((kinds[kind] as JsonObject)?[part]) ?? 0;
        var parts = All.Where(k => k != Other || Number(k, "added") != 0)
            .Select(k => string.Create(CultureInfo.InvariantCulture, $"{Number(k, "added")} {k}"));
        var removed = All.Sum(k => Number(k, "deleted"));
        return $"{BlockStart}\n**Lines added:** {string.Join(" · ", parts)} ({removed.ToString(CultureInfo.InvariantCulture)} removed)\n{BlockEnd}";
    }

    /// <summary>
    /// The description with the block: in place of the block that it has, else before everything. A block inside a code
    /// fence is an example in the text, not the block.
    /// </summary>
    public static string WithBlock(string body, string block)
    {
        foreach (Match m in BlockRegex().Matches(body))
        {
            if (FenceRegex().Count(body[..m.Index]) % 2 == 0)
            {
                return body[..m.Index] + block + body[(m.Index + m.Length)..];
            }
        }

        return body.Length > 0 ? block + "\n\n" + body : block;
    }

    [GeneratedRegex(
        @"(^|/)(node_modules|vendor|vendored|third_party|dist|generated|__generated__|__snapshots__)/"
        + @"|(^|/)(package-lock\.json|npm-shrinkwrap\.json|packages\.lock\.json|pnpm-lock\.yaml|bun\.lockb|go\.sum|gradle\.lockfile)$"
        + @"|\.(lock|snap|map)$"
        + @"|\.min\.(js|mjs|cjs|css)$"
        + @"|\.(g|generated|designer)\.[^./]+$|\.pb\.go$|_pb2(_grpc)?\.py$"
        + @"|\.(png|jpe?g|gif|webp|avif|bmp|ico|icns|tiff?|svg|psd|pdf|woff2?|ttf|otf|eot|mp[34]|wav|ogg|webm|mov"
        + @"|zip|gz|tgz|7z|rar|tar|jar|nupkg|exe|dll|so|dylib|bin|wasm|db|sqlite)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex OtherRegex();

    [GeneratedRegex(@"(^|/)(tests?|__tests__|spec|e2e|[^/]*\.(Tests|Testing))/", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TestFolderRegex();

    [GeneratedRegex(@"\.(test|spec)\.[^/]+$|(^|/)test_[^/]*\.py$|_(test|tests|spec)\.(py|go|rb|dart|exs|c|cc|cpp)$|(^|/)conftest\.py$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TestFileRegex();

    // with the case: "Latest.cs" is not a test
    [GeneratedRegex(@"(^|/|[a-z0-9_])Tests?\.(cs|fs|vb|java|kt|swift|php|scala|groovy)$", RegexOptions.CultureInvariant)]
    private static partial Regex TestTypeRegex();

    [GeneratedRegex(@"(^|/)docs/|\.(md|mdx|markdown|rst|adoc|asciidoc)$|(^|/)(README|LICENSE|CHANGELOG)(\.[^/]*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DocsRegex();

    [GeneratedRegex(@"^<!-- aiflow:lines -->[ \t]*\r?\n(?:(?!<!-- aiflow:lines -->).*\n){0,10}?<!-- /aiflow:lines -->",
        RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex BlockRegex();

    [GeneratedRegex(@"^ {0,3}(```|~~~)", RegexOptions.Multiline | RegexOptions.CultureInvariant)]
    private static partial Regex FenceRegex();
}
