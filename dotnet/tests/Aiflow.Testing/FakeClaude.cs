using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Tools;

namespace Aiflow.Testing;

/// <summary><c>FakeClaude</c> of <c>tests/helpers.py</c>: launch makes a working session, resume wakes one by its sessionId.</summary>
public sealed class FakeClaude(TimeProvider? clock = null) : IClaude
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    public Dictionary<string, JsonObject> Sessions { get; } = [];

    /// <summary>The launches: agent, name, prompt, sid and the options that were set.</summary>
    public List<JsonObject> Launched { get; } = [];

    public List<JsonObject> Resumed { get; } = [];

    public List<string> Removed { get; } = [];

    public List<string> Stopped { get; } = [];

    public string LogText { get; set; } = string.Empty;

    public bool FailLaunch { get; set; }

    /// <summary>How many times a launch was tried, failed ones too.</summary>
    public int LaunchCalls { get; private set; }

    /// <summary>What a failed launch prints.</summary>
    public string LaunchOutput { get; set; } = "launch failed";

    public bool FailResume { get; set; }

    /// <summary><c>fork_on_resume</c>: claude --resume --bg copies a live session instead of continuing it.</summary>
    public bool ForkOnResume { get; set; }

    /// <summary>Sessions open in an external terminal tab (claude attach).</summary>
    public HashSet<string> AttachedIds { get; } = [];

    /// <summary>Sessions open only in a console of the panel (claude attach under a registered console).</summary>
    public HashSet<string> PanelIds { get; } = [];

    public IReadOnlyDictionary<string, JsonObject> Agents() =>
        Sessions.ToDictionary(x => x.Key, x => (JsonObject)x.Value.DeepClone());

    public (string? Sid, string Output) Launch(string? agent, string name, string? prompt, string? model = null,
        string? effort = null, string? mode = null, string? worktree = null, long window = 0, string? system = null,
        IReadOnlyList<string>? dirs = null)
    {
        LaunchCalls++;
        if (FailLaunch)
        {
            return (null, LaunchOutput);
        }

        var sid = $"s{Sessions.Count + 1}";
        Sessions[sid] = new JsonObject
        {
            ["id"] = sid,
            ["name"] = name,
            ["state"] = "working",
            ["sessionId"] = $"uuid-{sid}",
            ["updatedAt"] = Time.Iso(_clock),
        };
        var launch = new JsonObject { ["agent"] = agent, ["name"] = name, ["prompt"] = prompt, ["sid"] = sid };
        // **kw of Python: only the options the caller passed
        AddSet(launch, "model", model);
        AddSet(launch, "effort", effort);
        AddSet(launch, "mode", mode);
        AddSet(launch, "worktree", worktree);
        if (window != 0)
        {
            launch["window"] = window;
        }

        AddSet(launch, "system", system);
        AddDirs(launch, dirs);
        Launched.Add(launch);
        return (sid, string.Empty);
    }

    public (string? Sid, string Output) Resume(string sessionId, string? prompt, string? mode = null, string? cwd = null,
        string? model = null, string? effort = null, long window = 0, string? name = null, IReadOnlyList<string>? dirs = null)
    {
        if (FailResume)
        {
            return (null, "resume failed");
        }

        foreach (var (key, value) in Sessions.ToList())
        {
            if (Py.AsString(value["sessionId"]) != sessionId)
            {
                continue;
            }

            var sid = key;
            var s = value;
            if (ForkOnResume && Py.Truthy(s["pid"]))
            {
                sid = $"s{Sessions.Count + 1}";
                s = (JsonObject)s.DeepClone();
                s["id"] = sid;
                s["sessionId"] = $"uuid-{sid}";
                s["pid"] = 9000 + Sessions.Count;
                Sessions[sid] = s;
            }

            s["state"] = "working";
            var resumed = new JsonObject { ["sid"] = sid, ["prompt"] = prompt, ["model"] = model, ["effort"] = effort };
            if (window > 0)
            {
                resumed["window"] = window;
            }

            AddDirs(resumed, dirs);
            Resumed.Add(resumed);
            return (sid, string.Empty);
        }

        return (null, "no such session");
    }

    public string Logs(string sid) => LogText;

    public bool Stop(string sid)
    {
        if (Sessions.TryGetValue(sid, out var s))
        {
            s["state"] = "stopped";
            s.Remove("pid");
            Stopped.Add(sid);
        }

        return true;
    }

    public bool Rm(string sid)
    {
        Removed.Add(sid);
        return true;
    }

    public Attachment Attached(string sid) =>
        AttachedIds.Contains(sid) ? Attachment.External : PanelIds.Contains(sid) ? Attachment.Panel : Attachment.None;

    /// <summary><c>finish_turn</c>: the session ends its turn <paramref name="minutesAgo"/> minutes ago.</summary>
    public void FinishTurn(string sid, string state = "done", double minutesAgo = 0)
    {
        Sessions[sid]["state"] = state;
        Sessions[sid]["updatedAt"] = Time.Iso(Time.Now(_clock) - TimeSpan.FromMinutes(minutesAgo));
    }

    // only when the caller gave folders: the other launches keep their old shape
    private static void AddDirs(JsonObject o, IReadOnlyList<string>? dirs)
    {
        if (dirs is { Count: > 0 })
        {
            o["dirs"] = new JsonArray([.. dirs.Select(d => (JsonNode?)d)]);
        }
    }

    private static void AddSet(JsonObject o, string key, string? value)
    {
        if (value is not null)
        {
            o[key] = value;
        }
    }
}
