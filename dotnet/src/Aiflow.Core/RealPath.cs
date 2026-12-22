namespace Aiflow.Core;

/// <summary>
/// Paths with every link followed, and comparisons of them: the same path, a path inside a folder. Windows compares
/// paths without case, other systems with case.
/// </summary>
public static class RealPath
{
    private static readonly StringComparison Comparison =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>
    /// The path in one form, without a look at the disk: on Windows <c>/</c> is <c>\</c>; a separator at the end is
    /// dropped (except of a root).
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
    /// The full path with every link (symlink, junction) on the way followed; the part that does not exist is kept as it
    /// is. Throws <see cref="IOException"/> for a link loop.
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
    /// <paramref name="path"/> is <paramref name="dir"/> or lies in it, after <see cref="Resolve"/> of both. An error while
    /// resolving means "not inside".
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

    /// <summary>Both paths are the same after <see cref="Resolve"/>; an error while resolving is "not the same".</summary>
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
