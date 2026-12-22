using System.Globalization;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Tools;
using Aiflow.Tools.Sessions;

namespace Aiflow.Testing;

/// <summary>
/// Claude Code for the tests of the queue: a launch makes a working session <c>claude-&lt;8 hex&gt;</c> with a conversation
/// id, a resume finds it by either id. An entry a test adds under an id without a prefix is a background session of an
/// older aiflow: its resume makes a new session on the same conversation. The holder itself (chat, events, launch options)
/// is tested with <see cref="FakeAgentCli"/>.
/// </summary>
public sealed class FakeClaude(TimeProvider? clock = null) : IAgentCli
{
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private int _made;

    public string Tool => CliCatalog.Claude;

    public Dictionary<string, JsonObject> Sessions { get; } = [];

    /// <summary>The launches: agent, name, prompt, sid and the options that were set.</summary>
    public List<JsonObject> Launched { get; } = [];

    public List<JsonObject> Resumed { get; } = [];

    public List<string> Removed { get; } = [];

    public List<string> Stopped { get; } = [];

    /// <summary>Called with the id of each new session, e.g. to write its record.</summary>
    public Action<string>? Added { get; set; }

    public string LogText { get; set; } = string.Empty;

    public bool FailLaunch { get; set; }

    /// <summary>How many times a launch was tried, failed ones too.</summary>
    public int LaunchCalls { get; private set; }

    /// <summary>What a failed launch prints.</summary>
    public string LaunchOutput { get; set; } = "launch failed";

    public bool FailResume { get; set; }

    /// <summary>The id of the <paramref name="n"/>-th session this fake makes.</summary>
    public static string Sid(int n) => "claude-" + n.ToString("x8", CultureInfo.InvariantCulture);

    /// <summary>The conversation of <see cref="Sid"/>.</summary>
    public static string Uuid(int n) => "00000000-0000-4000-8000-" + n.ToString("x12", CultureInfo.InvariantCulture);

    IReadOnlyDictionary<string, JsonObject> IAgentCli.Sessions() =>
        Sessions.ToDictionary(x => x.Key, x => (JsonObject)x.Value.DeepClone());

    public string? SessionId(string sid) => Sessions.TryGetValue(sid, out var s) ? JsonRead.AsString(s["sessionId"]) : null;

    public (string? Sid, string Output) Launch(LaunchSpec spec)
    {
        LaunchCalls++;
        if (FailLaunch)
        {
            return (null, LaunchOutput);
        }

        var sid = Add(spec.Name, null);
        var launch = new JsonObject { ["agent"] = spec.Agent, ["name"] = spec.Name, ["prompt"] = spec.Prompt, ["sid"] = sid };
        AddSet(launch, "model", spec.Model);
        AddSet(launch, "effort", spec.Effort);
        AddSet(launch, "mode", spec.Mode);
        AddSet(launch, "worktree", spec.Worktree);
        if (spec.Window != 0)
        {
            launch["window"] = spec.Window;
        }

        AddSet(launch, "system", spec.System);
        AddDirs(launch, spec.Dirs);
        Launched.Add(launch);
        return (sid, string.Empty);
    }

    public (string? Sid, string Output) Resume(string sessionId, string? prompt, LaunchSpec spec)
    {
        if (FailResume)
        {
            return (null, "resume failed");
        }

        // the newest one: an old session and the one that took its conversation have the same conversation id
        var key = Sessions.ContainsKey(sessionId)
            ? sessionId
            : Sessions.LastOrDefault(s => JsonRead.AsString(s.Value["sessionId"]) == sessionId).Key;
        if (key is null)
        {
            return (null, "no such session");
        }

        var sid = HostedSessions.ToolOf(key) is null ? Add(spec.Name, JsonRead.AsString(Sessions[key]["sessionId"])) : key;
        Sessions[sid]["state"] = "working";
        var resumed = new JsonObject { ["sid"] = sid, ["prompt"] = prompt, ["model"] = spec.Model, ["effort"] = spec.Effort };
        if (spec.Window > 0)
        {
            resumed["window"] = spec.Window;
        }

        if (sid != key)
        {
            AddSet(resumed, "agent", spec.Agent); // what only a new session on the conversation takes
            AddSet(resumed, "system", spec.System);
        }

        AddDirs(resumed, spec.Dirs);
        Resumed.Add(resumed);
        return (sid, string.Empty);
    }

    /// <summary>The session CLIs of the project <paramref name="root"/> with this Claude Code among them.</summary>
    public SessionClis With(string root, HostedSeams? seams = null) =>
        new([.. SessionClis.HostedOf(root, seams).Where(c => c.Tool != Tool), this]);

    private string Add(string name, string? conversation)
    {
        var n = ++_made;
        Sessions[Sid(n)] = new JsonObject
        {
            ["id"] = Sid(n),
            ["name"] = name,
            ["tool"] = Tool,
            ["state"] = "working",
            ["sessionId"] = conversation ?? Uuid(n),
            ["updatedAt"] = Time.Iso(_clock),
        };
        Added?.Invoke(Sid(n));
        return Sid(n);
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

    public IReadOnlyList<string> AttachCommand(string sid, bool running) => ["aiflow", "session-events", sid, "--chat"];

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
