using System.Text.Json.Nodes;

namespace Aiflow.Server.Tests.Panel;

/// <summary>
/// The panel shows each value of the state as text, whatever its JSON type is. The real modules of the page run in node
/// with a small stand-in of the DOM.
/// </summary>
public sealed class PanelValuesTests
{
    /// <summary>A text with markup in a field where the page expects a number or a plain word.</summary>
    private const string Text = "7\"><u>7</u>";

    private const string Escaped = "7&quot;&gt;&lt;u&gt;7&lt;/u&gt;";

    // `el(id)` is the element of the page, `load(name)` a module of it, `v` the value under test
    private const string Page = """
        const made = new Map();
        const make = () => ({ dataset: {}, style: {}, innerHTML: "", textContent: "", content: "", hidden: false, contains: () => false,
          classList: { add() {}, remove() {}, toggle() {} }, setAttribute() {}, addEventListener() {}, querySelector: () => null, querySelectorAll: () => [] });
        const el = (id) => { if (!made.has(id)) made.set(id, make()); return made.get(id); };
        globalThis.window = globalThis;
        globalThis.addEventListener = () => {};
        globalThis.document = Object.assign(make(), { getElementById: el, documentElement: make(), createElement: make });
        const load = (name) => import(input.root + name + ".js");
        const v = input.v;
        const usage = { input: v, output: v, cache_read: v, cache_write: v, cycles: v, cost: v };
        (async () => {
          const { S } = await load("state");
          S.LANG = "en";
          S.STATIONS = (await load("core")).STATIONS_EN;

        """;

    private static JsonNode Run(string script, JsonNode? v) => PanelTests.Node(
        Page + script + "\n})().then((out) => { process.stdout.write(JSON.stringify(out)); process.exit(0); });",
        new JsonObject { ["root"] = PanelFiles.ModuleRoot.AbsoluteUri, ["v"] = v });

    [Theory]
    [InlineData("\"12\"")]
    [InlineData("\"<u>7</u>\"")]
    [InlineData("true")]
    [InlineData("[7]")]
    [InlineData("{\"a\":7}")]
    [InlineData("null")]
    public void A_number_helper_gives_no_text_of_another_type(string value)
    {
        var result = Run("""
            const a = await load("actions"), { kTok } = await load("chat-context");
            return [a.num(v), a.tokens(v), kTok(v), a.money(v), a.rowMoney(v), a.hitText({ input: v, cache_read: v }), a.cyclesTotal({ cycles: { worker: v, planner: 2 } })];
            """, JsonNode.Parse(value));

        Assert.Equal("""["0","0","0","—","—","—",2]""", result.ToJsonString(Plain));
    }

    [Fact]
    public void A_number_helper_formats_numbers()
    {
        var result = Run("""
            const a = await load("actions"), { kTok } = await load("chat-context");
            return [0, 0.004, 0.31, 1.5, 150, 1234, 2500000].map(n => [a.num(n), a.tokens(n), kTok(n), a.money(n), a.rowMoney(n)].join(" "));
            """, null);

        Assert.Equal(
            [
                "0 0 0 $0 $0",
                "0.004 0.004 0.004 $0.004 $0.004",
                "0.31 0.31 0.31 $0.310 $0.31",
                "1.5 1.5 1.5 $1.50 $1.50",
                "150 150 150 $150 $150",
                "1,234 1k 1.2K $1234 $1234",
                "2,500,000 2.5M 2.5M $2500000 $2500000",
            ],
            result.AsArray().Select(x => x!.GetValue<string>()));
    }

    private static readonly System.Text.Json.JsonSerializerOptions Plain =
        new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private const string UsageTable = """
        const { renderUsage } = await load("actions");
        const p = { key: "webshop", name: "webshop", cost: v, usage: { "model-a": usage }, tasks: [{ id: "task-1", usage: { "model-a": usage } }] };
        S.last = { projects: [p, { ...p, key: "shared-lib", name: "shared-lib" }] };
        renderUsage();
        return el("usagebody").innerHTML;
        """;

    private const string UsagePage = """
        const { renderUsagePage, upage } = await load("usage");
        S.last = { projects: [] };
        upage.data = { rows: [{ project: "webshop", tasks: [{ id: "task-1", model: "model-a", ...usage }] }],
          totals: { claude_tokens: v, opencode_tokens: v, opencode_tasks: v, cache_percent: v, cost: v } };
        renderUsagePage();
        return el("upage").innerHTML;
        """;

    private const string GoalTag = """
        const { goalTag } = await load("columns");
        return goalTag({ goal: "goal-1", goal_round: v });
        """;

    private const string SessionStep = """
        const { bricks, initBricks } = await load("bricks");
        initBricks();
        const half = { key: "s-1", state: "done" };
        return bricks({ key: "webshop" }, { id: "task-1", stage: 5, state: "in_review", session_steps: { items: [], rounds: [{ n: v, review: half, fix: { ...half, state: v } }] } },
          { kind: "run", blockers: [] }, {}, "", "");
        """;

    private const string CiChip = """
        const { amChip } = await load("ci");
        return amChip("webshop|task-1", { step_scripts: [{ hook: "after_merge", status: v, scripts: [] }] });
        """;

    private const string Settings = """
        const { loadSettings } = await load("psettings");
        const field = (c) => ({ kind: c.kind, label: c.key, hint: "", controls: [{ placeholder: "", empty: "", ...c }] });
        const answer = { file: "config.json", models: { tools: [] }, sections: [{ id: v, title: "All", fields: [
          field({ kind: "num", key: "rounds", min: v }), field({ kind: "text", key: "name", width: v, max: v }), field({ kind: "list", key: "paths", max: v })] }],
          options: [{ key: "rounds", value: 2, default: 1, is_set: true }, { key: "name", value: "a", default: "", is_set: true }, { key: "paths", value: [], default: [] }] };
        globalThis.fetch = async () => ({ status: 200, ok: true, json: async () => answer });
        S.psKey = "webshop";
        await loadSettings();
        return el("psbody").innerHTML;
        """;

    private const string Statistics = """
        const { daily, renderDaily } = await load("stats");
        const stats = (tasks) => ({ tasks, finished: v, cancelled: v, active: v, human: { tasks: v, times: v }, hours: { tasks: 1, median: v, p90: v },
          cost: { median: v, total: v }, rounds: { average: v }, stages: [{ state: "in_progress", tasks: v, median: v }] });
        S.last = { projects: [{ key: "webshop", name: "webshop", stats: stats(10) }, { key: "shared-lib", name: "shared-lib", stats: stats(v) }] };
        const roles = { planner: v, worker: v };
        daily.data = { days: 7, rows: [{ date: "2026-01-02", created: v, finished: v, cancelled: v, cost: roles, tokens: roles, finished_tokens: roles,
          cache: usage, cache_claude: usage, cache_reviewer: usage, lines: { added: v, deleted: v, prs: v } }] };
        renderDaily();
        return ["dtiles", "dcharts", "dprojs", "dtable"].map(id => el(id).innerHTML).join("\n");
        """;

    private const string ContextWindow = """
        const { contextButton, paintContext } = await load("chat-context");
        const box = make();
        const ch = { sid: "s-1", el: { querySelector: () => box }, ctx: { open: true, want: null, groups: new Set(["mcp_tools", "memory_files", "mcp_deferred"]) },
          status: { compact: true, window: v, window_default: v, window_setting: "session_window" },
          events: new Map([["a", { kind: "usage", seq: 1, context: v, window: v }], ["b", { kind: "context", seq: 2, used: v, window: v, threshold: v,
            categories: [{ key: "messages", tokens: v }], groups: { mcp_tools: [{ server: "docs", tools: v, tokens: v }], memory_files: [{ path: "a.md", tokens: v }],
              mcp_deferred: [{ server: "docs", tools: v }] } }]]) };
        paintContext(ch, false);
        return contextButton(ch) + box.innerHTML;
        """;

    public static TheoryData<string, string, string[], string[]> Renderers => new()
    {
        {
            "the usage table", UsageTable,
            ["<td>0</td><td>0</td><td>0</td><td>0</td><td>0</td><td class=\"hit\">—</td><td class=\"cost\">—</td>", "<td class=\"cost\">$0</td>"],
            ["<td>7</td><td>7</td><td>7</td><td>7</td><td>7</td><td class=\"hit\">33%</td><td class=\"cost\">$7.00</td>",
                "<td>14</td><td>14</td><td>14</td><td>14</td><td>14</td><td class=\"hit\">33%</td><td class=\"cost\">$14.00</td>"]
        },
        {
            "the usage page", UsagePage,
            ["<td>0</td><td>0</td><td>0</td><td>0</td><td>0</td><td>—</td><td>$0.00</td>", "<div class=\"tv\">0%</div>", "review: 0 tasks"],
            ["<td>7</td><td>7</td><td>7</td><td>7</td><td>7</td><td>33%</td><td>$7.00</td>", "<div class=\"tv\">7%</div>", "review: 7 tasks"]
        },
        { "the goal tag", GoalTag, [$"round {Escaped}</span>"], ["round 7</span>"] },
        {
            "the session step", SessionStep,
            [$"<span class=\"rn\">r{Escaped}</span>", $"class=\"rh {Escaped}\""],
            ["<span class=\"rn\">r7</span>", "class=\"rh done\"", "class=\"rh 7\""]
        },
        { "the CI chip", CiChip, [$"class=\"ci-chip ci-{Escaped}\""], ["class=\"ci-chip ci-7\""] },
        {
            "the settings controls", Settings,
            [$"data-fid=\"{Escaped}:0\"", $"min=\"{Escaped}\"", $"data-w=\"{Escaped}\"", $"maxlength=\"{Escaped}\" spellcheck"],
            ["data-fid=\"7:0\"", "data-reset=\"7:1\"", "min=\"7\"", "data-w=\"7\"", "maxlength=\"7\" spellcheck"]
        },
        {
            "the statistics", Statistics,
            ["<td>10</td><td>0</td><td class=\"none\">—</td><td>0</td>", "<td>— (—)</td><td>—</td><td>—</td><td class=\"tot\">$0.00</td>",
                "<td>0</td><td>0</td><td>0</td><td>0.00</td><td>0.00</td>", "<span class=\"val\">$0.00</span>", "+0 / −0"],
            ["<td>10</td><td>7</td><td class=\"bad\">7</td><td>7</td>", "<td>7.0 h (7.0 h)</td><td>7.0</td><td>$7.00</td><td class=\"tot\">$7.00</td>",
                "<td>7</td><td>7</td><td>7</td><td>7.00</td><td>7.00</td>", "<span class=\"val\">$14.00</span>", "+7 / −7"]
        },
        {
            "the context window", ContextWindow,
            [$"data-cxpick=\"{Escaped}\">0</button>", "<span class=\"cxmeta\">0</span>"],
            ["data-cxpick=\"7\">7</button>", "<span class=\"cxmeta\">7</span>", "Used 100%", "docs — 7 tools"]
        },
    };

    [Theory]
    [MemberData(nameof(Renderers))]
    public void A_text_in_a_field_of_a_number_or_a_word_is_shown_as_text(string part, string script, string[] text, string[] number)
    {
        var html = Run(script, Text).GetValue<string>();
        Assert.False(html.Contains("<u>", StringComparison.Ordinal), $"{part}: {html}");
        Assert.All(text, expected => Assert.Contains(expected, html, StringComparison.Ordinal));

        // a number in the same fields looks as before
        html = Run(script, 7).GetValue<string>();
        Assert.All(number, expected => Assert.Contains(expected, html, StringComparison.Ordinal));
    }
}
