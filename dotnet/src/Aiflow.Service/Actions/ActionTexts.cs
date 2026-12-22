using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.Service.Actions;

/// <summary>The helpers of the panel actions: who sent an action, and the id of a new task.</summary>
public static partial class ActionTexts
{
    /// <summary>The origin of a command that came through the server: <c>remote:&lt;user&gt;</c>.</summary>
    public const string RemotePrefix = "remote:";

    /// <summary>The largest length of a task id made from a title.</summary>
    public const int IdMax = 40;

    /// <summary>The user of the server who sent the command; null: the local panel.</summary>
    public static string? RemoteUser(string origin) =>
        origin.StartsWith(RemotePrefix, StringComparison.Ordinal) ? origin[RemotePrefix.Length..] : null;

    /// <summary>Where the action came from, for the texts of events: (Russian, English).</summary>
    public static (string Ru, string En) Source(string origin) =>
        RemoteUser(origin) is { } user ? ($"remote: {user}", $"remote: {user}") : ("из панели", "from the panel");

    /// <summary><see cref="Source"/> in the language of the interface.</summary>
    public static string By(string origin)
    {
        var (ru, en) = Source(origin);
        return Lang.L(ru, en);
    }

    /// <summary>
    /// A task id from a title: lowercase latin letters and digits, a hyphen for the rest, at most
    /// <see cref="IdMax"/> characters. Nothing left: <c>task-&lt;6 hex&gt;</c>. A taken id (a task, or a folder in
    /// <c>runs</c>) gets <c>-2</c>, <c>-3</c>… within the same length.
    /// </summary>
    public static string TaskIdFor(Store store, string? title)
    {
        var slug = NotIdRegex().Replace((title ?? string.Empty).ToLowerInvariant(), "-").Trim('-');
        var baseId = (slug.Length > IdMax ? slug[..IdMax] : slug).Trim('-');
        if (baseId.Length == 0)
        {
            baseId = "task-" + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(3));
        }

        bool Taken(string tid) => store.Task(tid) is not null || Path.Exists(Path.Combine(store.Runs, tid));

        if (!Taken(baseId))
        {
            return baseId;
        }

        for (var n = 2; ; n++)
        {
            var tail = $"-{n}";
            var head = baseId.Length > IdMax - tail.Length ? baseId[..(IdMax - tail.Length)] : baseId;
            var tid = head.TrimEnd('-') + tail;
            if (!Taken(tid))
            {
                return tid;
            }
        }
    }

    [GeneratedRegex("[^a-z0-9]+")]
    private static partial Regex NotIdRegex();
}
