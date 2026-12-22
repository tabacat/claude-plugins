namespace Aiflow.Core;

/// <summary>
/// <c>pathlib.Path</c> semantics the engine relies on: <c>Path(s)</c> of a string, <c>resolve()</c>,
/// <c>relative_to</c> as "inside" and <c>==</c> of two resolved paths. Windows compares paths without case, as
/// <c>PureWindowsPath</c> does.
/// </summary>
public static class RealPath
{
    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// <c>str(Path(s))</c>: on Windows <c>/</c> is <c>\</c>; a separator at the end is dropped (except of a root).
    /// </summary>
    public static string Pure(string path)
    {
        if (OperatingSystem.IsWindows())
        {
            path = path.Replace('/', '\\');
        }

        return Path.TrimEndingDirectorySeparator(path);
    }

    /// <summary>
    /// <c>Path.resolve()</c> (not strict): the full path with every link (symlink, junction) on the way followed; the
    /// part that does not exist is kept as it is. Throws <see cref="IOException"/> for a link loop, as Python raises
    /// <c>OSError</c>/<c>RuntimeError</c>.
    /// </summary>
    public static string Resolve(string path)
    {
        var full = Path.GetFullPath(path);
        var root = Path.GetPathRoot(full) ?? string.Empty;
        var parts = full[root.Length..].Split(
            [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
        var current = root;
        for (var i = 0; i < parts.Length; i++)
        {
            var next = Path.Combine(current, parts[i]);
            FileSystemInfo info = Directory.Exists(next) ? new DirectoryInfo(next) : new FileInfo(next);
            if (!info.Exists)
            {
                return Path.Combine([next, .. parts[(i + 1)..]]);
            }

            if (info.LinkTarget is not null)
            {
                var target = info.ResolveLinkTarget(returnFinalTarget: true)
                    ?? throw new IOException("the link has no target: " + next);
                next = Path.TrimEndingDirectorySeparator(Path.GetFullPath(target.FullName));
            }

            current = next;
        }

        return current;
    }

    /// <summary>
    /// <c>p.resolve().relative_to(d.resolve())</c> succeeds: <paramref name="path"/> is <paramref name="dir"/> or lies
    /// in it. An error while resolving means "not inside" (Python's <c>OSError</c> branch).
    /// </summary>
    public static bool Inside(string path, string dir)
    {
        try
        {
            return InsideResolved(Resolve(path), Resolve(dir));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary><c>a.resolve() == b.resolve()</c>; an error while resolving is "not the same".</summary>
    public static bool Same(string a, string b)
    {
        try
        {
            return string.Equals(Resolve(a), Resolve(b), Comparison);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException
            or NotSupportedException)
        {
            return false;
        }
    }

    /// <summary><see cref="Inside"/> of two paths that are already resolved.</summary>
    public static bool InsideResolved(string path, string dir)
    {
        path = Path.TrimEndingDirectorySeparator(path);
        dir = Path.TrimEndingDirectorySeparator(dir);
        if (string.Equals(path, dir, Comparison))
        {
            return true;
        }

        var prefix = Path.EndsInDirectorySeparator(dir) ? dir : dir + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, Comparison);
    }
}
