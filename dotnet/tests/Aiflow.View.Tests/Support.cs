using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;

namespace Aiflow.View.Tests;

/// <summary>The real-tool guard is on before the first test of this assembly.</summary>
internal static class Guard
{
#pragma warning disable CA2255 // a test assembly sets the process-wide guard once
    [ModuleInitializer]
    internal static void Install() => ToolGuard.Install();
#pragma warning restore CA2255
}

/// <summary>No aiflow service runs: the panel has no address and <c>aiflow://</c> is not registered.</summary>
public sealed class NoPanel : IPanelLinks
{
    public static readonly NoPanel Instance = new();

    public string PanelUrl() => string.Empty;

    public bool ProtocolRegistered() => false;
}

/// <summary>Tests that change the process language or environment: not run in parallel with each other.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessStateCollection
{
    public const string Name = "Process state";
}

/// <summary>
/// A project, a home folder, a clock at 2026-12-14 12:00 in a zone of +03:00 and a language (Russian as
/// <c>tests/helpers.py</c> sets <c>AIFLOW_LANG=ru</c>, or English).
/// </summary>
public abstract class ViewCase : IDisposable
{
    private readonly string? _lang = Environment.GetEnvironmentVariable("AIFLOW_LANG");

    protected ViewCase(string lang = "ru")
    {
        UseLanguage(lang);
        Env = new TempEnv();
        Project = new TempProject();
        Clock = new FixedClock(
            DateTimeOffset.Parse("2026-12-14T09:00:00Z", CultureInfo.InvariantCulture),
            TimeZoneInfo.CreateCustomTimeZone("plus3", TimeSpan.FromHours(3), "plus3", "plus3"));
    }

    protected TempEnv Env { get; }

    protected TempProject Project { get; }

    protected FixedClock Clock { get; }

    protected Store Store => Project.Store;

    public static JsonObject J(string json) => (JsonObject)JsonNode.Parse(json)!;

    public static JsonArray A(string json) => (JsonArray)JsonNode.Parse(json)!;

    /// <summary>An integer node as a number.</summary>
    public static long N(JsonNode? node) => long.Parse(AiflowJson.NumberText((JsonValue)node!), CultureInfo.InvariantCulture);

    /// <summary>The Python JSON text without the white space: <c>2.0</c> stays a float, <c>2</c> an integer.</summary>
    public static string Compact(JsonNode? node) => Regex.Replace(AiflowJson.Text(node), @"\s+", string.Empty);

    /// <summary><c>ago</c>: the time some minutes before the clock, as the engine writes it.</summary>
    public string Ago(double minutes) => Iso(Clock.Now - TimeSpan.FromMinutes(minutes));

    /// <summary>The local noon (or another hour) <paramref name="daysAgo"/> days back, in UTC, as Claude Code writes it.</summary>
    public string At(int daysAgo, int hour = 12)
    {
        var local = TimeZoneInfo.ConvertTime(Clock.Now, Clock.LocalTimeZone).Date.AddDays(-daysAgo).AddHours(hour);
        return Iso(new DateTimeOffset(local, Clock.LocalTimeZone.GetUtcOffset(local)));
    }

    /// <summary>The steps of a history: (minutes ago, from, to, note, code).</summary>
    public JsonArray History(params (double Minutes, string From, string To, string? Note, string? Code)[] steps)
    {
        var array = new JsonArray();
        foreach (var (minutes, from, to, note, code) in steps)
        {
            var h = new JsonObject { ["at"] = Ago(minutes), ["from"] = from, ["to"] = to, ["note"] = note ?? string.Empty };
            if (code is not null)
            {
                h["code"] = code;
            }

            array.Add(h);
        }

        return array;
    }

    public JsonObject Add(string tid, JsonObject? fields = null)
    {
        var t = J($$$"""{"id": "{{{tid}}}", "text": "do {{{tid}}}", "kind": "task", "state": "in_progress", "history": [], "sessions": {}, "usage": {}}""");
        t["created_at"] = Iso(Clock.Now);
        Directory.CreateDirectory(Path.GetDirectoryName(Store.TaskPath(tid))!);
        Merge(t, fields);
        Store.SaveTask(t);
        return t;
    }

    /// <summary>
    /// <c>ProjectCase.add</c>: a task made by <c>normalize_task</c> (state <c>new</c>) from the id, a text and the intake
    /// fields among <paramref name="fields"/> (<c>depends_on</c>, <c>kind</c>, <c>complexity</c>); the other fields are
    /// set over it.
    /// </summary>
    public JsonObject AddNew(string tid, JsonObject? fields = null)
    {
        var raw = new JsonObject { ["id"] = tid, ["text"] = $"сделать {tid}" };
        foreach (var key in (string[])["depends_on", "kind", "complexity"])
        {
            if (fields is not null && fields.Remove(key, out var value))
            {
                raw[key] = value;
            }
        }

        var t = TaskIntake.NormalizeTask(raw, Clock);
        Merge(t, fields);
        Directory.CreateDirectory(Path.GetDirectoryName(Store.TaskPath(tid))!);
        Store.SaveTask(t);
        return t;
    }

    /// <summary><c>os.environ["AIFLOW_LANG"] = lang</c> in the middle of a test; the case restores the old value.</summary>
    protected static void UseLanguage(string lang)
    {
        Environment.SetEnvironmentVariable("AIFLOW_LANG", lang);
        Lang.Forget();
    }

    /// <summary><c>build_state</c> at the clock of the case, without a running service.</summary>
    public JsonObject State(JsonObject? sessions = null) =>
        ViewState.BuildState(Store, sessions, clock: Clock, links: NoPanel.Instance, version: "test");

    /// <summary>The row of a task in <see cref="State"/>.</summary>
    public JsonObject Row(string tid = "a", JsonObject? sessions = null) =>
        (JsonObject)((JsonArray)State(sessions)["tasks"]!).First(r => (string?)r!["id"] == tid)!;

    public void Patch(string tid, JsonObject fields)
    {
        var t = Store.Task(tid)!;
        Merge(t, fields);
        Store.SaveTask(t);
    }

    public void Dispose()
    {
        Project.Dispose();
        Env.Dispose();
        Environment.SetEnvironmentVariable("AIFLOW_LANG", _lang);
        Lang.Forget();
        GC.SuppressFinalize(this);
    }

    private static string Iso(DateTimeOffset t) => t.UtcDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static void Merge(JsonObject into, JsonObject? fields)
    {
        foreach (var (k, v) in (fields ?? []).ToList())
        {
            fields!.Remove(k);
            into[k] = v;
        }
    }
}
