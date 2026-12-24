using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Tools.Holder;
using Aiflow.Tools.Sessions;

namespace Aiflow.Tools.Tests;

/// <summary>The copy of the holder program and the reader of the unified event log.</summary>
[Collection(ProcessStateCollection.Name)]
public sealed class HolderTests : IDisposable
{
    private readonly TempEnv _env = new();

    public void Dispose() => _env.Dispose();

    private string Program(string text)
    {
        var path = Path.Combine(_env.Dir, "app", HolderInstall.ExeName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, text);
        return path;
    }

    [Fact]
    public void A_release_copies_the_holder_once_under_its_version()
    {
        var home = Path.Combine(_env.Dir, "home");
        var source = Program("v1");

        var (path, error) = HolderInstall.Ensure(home, source, "1.4.0");

        Assert.Null(error);
        Assert.Equal(Path.Combine(home, "holder", "1.4.0", HolderInstall.ExeName), path);
        Assert.Equal("v1", File.ReadAllText(path!));
        Assert.Equal((path, null), HolderInstall.Ensure(home, source, "1.4.0"));
    }

    [Fact]
    public void A_development_build_keys_the_copy_by_the_content()
    {
        var home = Path.Combine(_env.Dir, "home");
        var source = Program("build one");
        var first = HolderInstall.Ensure(home, source, BuildInfo.DevVersion).Path!;
        File.WriteAllText(source, "build two, longer");
        File.SetLastWriteTimeUtc(source, DateTime.UtcNow.AddMinutes(1));

        var second = HolderInstall.Ensure(home, source, BuildInfo.DevVersion).Path!;

        Assert.NotEqual(first, second);
        Assert.StartsWith(BuildInfo.DevVersion + "-", Path.GetFileName(Path.GetDirectoryName(second)));
        Assert.Equal("build one", File.ReadAllText(first)); // a running holder keeps its copy
        Assert.Equal("build two, longer", File.ReadAllText(second));
    }

    [Fact]
    public void A_missing_holder_is_an_error_that_names_the_way_out()
    {
        var (path, error) = HolderInstall.Ensure(_env.Dir, Path.Combine(_env.Dir, "none"), "1.0.0");

        Assert.Null(path);
        Assert.Contains(HolderInstall.Variable, error);
    }

    private static JsonObject Row(long seq, int turn, string kind, JsonObject? fields = null)
    {
        var row = new JsonObject { ["v"] = 1, ["seq"] = seq, ["at"] = "2026-12-01T10:00:00Z", ["turn"] = turn, ["kind"] = kind };
        foreach (var (k, v) in fields ?? [])
        {
            row[k] = v?.DeepClone();
        }

        return row;
    }

    private static long N(JsonNode? n) => n?.GetValue<long>() ?? 0;

    [Fact]
    public void The_unified_log_shows_the_last_state_of_each_part_and_counts_only_ended_turns()
    {
        var sid = "opencode-0000abcd";
        HostedSessions.Write(new JsonObject { ["sid"] = sid, ["tool"] = "opencode", ["format"] = HolderEvents.Format, ["status"] = "running" });
        var rows = new[]
        {
            Row(1, 1, "turn_start", new JsonObject { ["model"] = "m" }),
            Row(2, 1, "user", new JsonObject { ["id"] = "u1", ["text"] = "go", ["source"] = "queue" }),
            Row(3, 1, "tool", new JsonObject { ["id"] = "t1", ["name"] = "shell", ["input"] = new JsonObject { ["command"] = "ls" }, ["status"] = "running" }),
            Row(4, 1, "tool", new JsonObject { ["id"] = "t1", ["name"] = "shell", ["input"] = new JsonObject { ["command"] = "ls" }, ["status"] = "done" }),
            Row(5, 1, "usage", new JsonObject { ["id"] = "s1", ["input"] = 10, ["output"] = 2, ["reasoning"] = 1, ["cache_read"] = 4, ["cache_write"] = 0 }),
            Row(6, 1, "text", new JsonObject { ["id"] = "x1", ["text"] = "first answer" }),
            Row(7, 1, "turn_end", new JsonObject { ["reason"] = "stop" }),
            // what fills the context is no usage: it changes no figure below
            Row(8, 1, "context", new JsonObject { ["id"] = "context", ["used"] = 5000, ["window"] = 200000, ["categories"] = new JsonArray(new JsonObject { ["key"] = "messages", ["tokens"] = 5000 }) }),
            Row(9, 2, "turn_start", new JsonObject { ["model"] = "m" }),
            Row(10, 2, "ask", new JsonObject { ["id"] = "per_1", ["ask_kind"] = "permission", ["text"] = "Run rm?", ["options"] = new JsonArray("once", "reject") }),
            Row(11, 2, "usage", new JsonObject { ["id"] = "s2", ["input"] = 99, ["output"] = 0, ["reasoning"] = 0, ["cache_read"] = 0, ["cache_write"] = 0 }),
        };
        File.WriteAllText(HostedSessions.EventLog(sid), string.Concat(rows.Select(r => AiflowJson.Line(r) + "\n")));

        var shown = HostedSessions.Shown(sid);
        Assert.Single(HostedSessions.Lines(sid), l => l.Show?.Contains("$ ls", StringComparison.Ordinal) == true); // replaced by id
        Assert.Contains("> go", shown);
        Assert.Contains("? Run rm? [once / reject]", shown);
        Assert.Equal("Run rm?", HostedSessions.LastWords(sid)); // the question waits for the user

        // the running turn is not counted yet; the input is counted without its cached part, as in the old log
        var usage = HostedSessions.TurnUsage(sid)!;
        Assert.Equal((6L, 3L, 4L), (usage["input"]!.GetValue<long>(), usage["output"]!.GetValue<long>(), usage["cache_read"]!.GetValue<long>()));
        var totals = HostedSessions.Totals(sid)!;
        Assert.Equal((6L, 3L, 4L), (N(totals.Models["m"]!["input"]), N(totals.Models["m"]!["output"]), N(totals.Models["m"]!["cache_read"])));
        Assert.Equal(10L, totals.LastInput);

        var talk = HostedSessions.Conversation(sid);
        Assert.Contains(talk, m => JsonRead.AsString(m["who"]) == "user" && JsonRead.AsString(m["text"]) == "go");
        Assert.Contains(talk, m => JsonRead.AsString(m["who"]) == "assistant" && JsonRead.AsString(m["text"]) == "first answer");
        Assert.All(talk.Where(m => JsonRead.AsString(m["who"]) == "user"), m => Assert.Equal("2026-12-01T10:00:00Z", JsonRead.AsString(m["at"])));
    }

    [Fact]
    public void An_old_opencode_log_without_a_format_is_still_read_as_opencode_run_output()
    {
        var sid = "opencode-0000beef";
        HostedSessions.Write(new JsonObject { ["sid"] = sid, ["tool"] = "opencode", ["status"] = "idle" });
        JsonObject[] rows =
        [
            new() { ["aiflow"] = "turn", ["model"] = "m", ["prompt_at"] = "2026-11-01T10:00:00Z", ["prompt"] = "go" },
            new() { ["type"] = "step_start", ["sessionID"] = "ses_1", ["part"] = new JsonObject { ["type"] = "step-start" } },
            new() { ["type"] = "text", ["sessionID"] = "ses_1", ["part"] = new JsonObject { ["type"] = "text", ["text"] = "old answer" } },
            new()
            {
                ["type"] = "step_finish",
                ["sessionID"] = "ses_1",
                ["part"] = new JsonObject
                {
                    ["reason"] = "stop",
                    ["tokens"] = new JsonObject
                    {
                        ["input"] = 700, ["output"] = 100, ["reasoning"] = 50,
                        ["cache"] = new JsonObject { ["read"] = 200, ["write"] = 10 },
                    },
                },
            },
        ];
        File.WriteAllText(HostedSessions.EventLog(sid), string.Concat(rows.Select(r => AiflowJson.Line(r) + "\n")));

        Assert.False(HolderEvents.IsFormat(HostedSessions.Read(sid)));
        Assert.Contains(HostedSessions.Lines(sid), l => l.Talk == "old answer");
        var usage = HostedSessions.TurnUsage(sid)!;
        Assert.Equal((500L, 150L, 200L, 10L),
            (N(usage["input"]), N(usage["output"]), N(usage["cache_read"]), N(usage["cache_write"])));
        var totals = HostedSessions.Totals(sid)!;
        Assert.Equal(500L, N(totals.Models["m"]!["input"]));
        Assert.Equal(710L, totals.LastInput);
        Assert.Contains(HostedSessions.Conversation(sid), m => JsonRead.AsString(m["who"]) == "assistant" && JsonRead.AsString(m["text"]) == "old answer");
    }

    private FakeAgentCli Fake(string version = "1.19.5")
    {
        Opencode.ForgetMajors();
        return new FakeAgentCli("opencode", _env.Dir, home: Path.Combine(_env.Dir, "home")) { OpencodeVersion = version };
    }

    private ReviewerSpec Spec(string sid, params string[] folders) =>
        new(sid, "reviewer", "Only read.\n", folders, "m/x", "high", new Dictionary<string, string> { ["GH_TOKEN"] = "" }, _env.Dir);

    // the record of a reviewer session with its launch, as the queue writes it
    private string Reviewer(FakeAgentCli fake)
    {
        var sid = HostedSessions.NewSid("opencode");
        HostedSessions.Write(new JsonObject
        {
            ["sid"] = sid,
            ["tool"] = "opencode",
            ["cwd"] = _env.Dir,
            ["status"] = HostedSessions.Idle,
            ["launch_fixed"] = true,
            ["launch"] = ((HolderCli)fake.Cli).ReviewerLaunch(Spec(sid)),
        }, fake.Seams.Home);
        return sid;
    }

    [Theory]
    [InlineData("1.19.5", 1)]
    [InlineData("2.0.1", 2)]
    public void A_reviewer_launch_of_opencode_only_reads(string version, int major)
    {
        try
        {
            var fake = Fake(version);
            var sid = HostedSessions.NewSid("opencode");
            var folder = Path.Combine(_env.Dir, "design");

            var launch = ((HolderCli)fake.Cli).ReviewerLaunch(Spec(sid, folder))!;

            Assert.Equal(("aiflow-reviewer", "m/x", "high", (long)major),
                (JsonRead.Str(launch["agent"]), JsonRead.Str(launch["model"]), JsonRead.Str(launch["variant"]), JsonRead.Int(launch["major"])!.Value));
            Assert.Equal(string.Empty, JsonRead.Str(launch["env"]!["GH_TOKEN"]));
            // the config of the working copy is not loaded: each major version has its own name for it
            Assert.Equal(("1", "1"),
                (JsonRead.Str(launch["env"]!["OPENCODE_DISABLE_PROJECT_CONFIG"]), JsonRead.Str(launch["env"]!["OPENCODE_CONFIG_PROJECT_DISABLE"])));
            var job = HostedSessions.JobDir(sid, fake.Seams.Home);
            var path = JsonRead.Str(launch["env"]![OpencodeCli.ConfigVariable]);
            Assert.Equal(Path.Combine(job, "opencode.json"), path);
            Assert.Equal("Only read.\n", File.ReadAllText(Path.Combine(job, "aiflow-reviewer.md")));
            var config = (JsonObject)AiflowJson.Read(path)!;
            var slashed = folder.Replace('\\', '/');
            if (major == 1)
            {
                var permission = config["agent"]!["aiflow-reviewer"]!["permission"]!;
                Assert.Equal(("deny", "deny", "allow"),
                    (JsonRead.Str(permission["edit"]), JsonRead.Str(permission["task"]), JsonRead.Str(permission["external_directory"]![slashed + "/**"])));
                OnlyReads([.. ((JsonObject)permission["bash"]!).Select(x => (x.Key, JsonRead.Str(x.Value)))]);
                return;
            }

            var agent = config["agents"]!["aiflow-reviewer"]!;
            Assert.Equal("Only read.\n", JsonRead.Str(agent["system"]));
            var rules = agent["permissions"]!.AsArray()
                .Select(x => (Action: JsonRead.Str(x!["action"]), Resource: JsonRead.Str(x["resource"]), Effect: JsonRead.Str(x["effect"]))).ToList();
            Assert.Contains(("edit", "*", "deny"), rules);
            Assert.Contains(("subagent", "*", "deny"), rules);
            OnlyReads([.. rules.Where(x => x.Action == "shell").Select(x => (x.Resource, x.Effect))]);

            // the last matching rule wins: the general denial stands before what it lets through
            var denied = rules.IndexOf(("external_directory", "*", "deny"));
            Assert.True(denied >= 0 && denied < rules.IndexOf(("external_directory", slashed + "/**", "allow")));
        }
        finally
        {
            Opencode.ForgetMajors();
        }
    }

    // the shell rules of the reviewer: the commands of the brief run, everything else is refused
    private static void OnlyReads(List<(string Pattern, string Effect)> rules)
    {
        string[] allowed =
        [
            "git diff", "git log", "git show", "gh pr view 7", "gh pr diff 7", "gh pr diff 7 --name-only",
            "git diff --name-only origin/main...HEAD", "git diff origin/main...HEAD -- src/App/a.cs", "git diff ai/x...HEAD -- \"a b.txt\"",
            "git diff 0abc123 4def567 --stat", "git show origin/main:CLAUDE.md", "git show origin/main:docs/ARCHITECTURE.md",
            "git log --oneline -5", "git log --format=\"%h %s\"", "git log -S'name'",
            "git log -1 && git show HEAD", "git log --grep=\"a|b\"",
        ];
        string[] refused =
        [
            "ls", "git status", "git push", "git difftool -x cmd", "git diff-files", "git showx", "gh pr edit 7", "gh pr viewer", "gh api user",
            "git diff --output=f", "git diff --output f", "git log -p --output=f", "git show HEAD --output=f", "git diff > f", "git diff HEAD >> f",
            "git diff $(cmd)", "git log `cmd`", "git diff {--stat,-p}", "git diff \"--out\"put=f", "git diff --out\"put=f\"", "git diff --'output=f'",
            "git diff -\"-output=f\"", "git diff --o\\utput=f", "git diff --outpu't=f'",
            "git log -1; cmd", "git log -1 && cmd", "git log -1 || cmd", "git log -1 | cmd", "git log -1 & cmd", "git log -1\ncmd",
        ];
        Assert.All(allowed, command => Assert.Equal((command, "allow"), (command, Effect(rules, command))));
        Assert.All(refused, command => Assert.Equal((command, "deny"), (command, Effect(rules, command))));
    }

    // opencode (checked with 1.19.5 and 2.2.0) checks each command of a chain by itself: one that is not allowed refuses all
    private static string? Effect(List<(string Pattern, string Effect)> rules, string line)
    {
        var parts = Regex.Matches(line, "(?:\"[^\"]*\"|'[^']*'|[^;&|\n])+").Select(m => PartEffect(rules, m.Value.Trim())).ToList();
        return parts.Find(effect => effect != "allow") ?? "allow";
    }

    // as opencode matches: the last match wins, `*` is any text, a pattern that ends in " *" also takes the bare command, and
    // a backslash is read as a slash
    private static string? PartEffect(List<(string Pattern, string Effect)> rules, string command) => rules.LastOrDefault(rule =>
    {
        var pattern = Regex.Escape(rule.Pattern.Replace('\\', '/')).Replace("\\*", ".*", StringComparison.Ordinal).Replace("\\ ", " ", StringComparison.Ordinal);
        pattern = pattern.EndsWith(" .*", StringComparison.Ordinal) ? pattern[..^3] + "( .*)?" : pattern;
        return Regex.IsMatch(command.Replace('\\', '/'), $"^{pattern}$", RegexOptions.Singleline);
    }).Effect;

    [Fact]
    public void A_reviewer_launch_keeps_the_config_the_user_named_in_the_environment()
    {
        try
        {
            var fake = Fake("1.19.5");
            var own = Path.Combine(_env.Dir, "own.json");
            File.WriteAllText(own, """{"provider": {"acme": {"name": "Acme"}}}""");
            var spec = Spec(HostedSessions.NewSid("opencode")) with
            {
                UserEnv = new Dictionary<string, string> { [OpencodeCli.ConfigVariable] = own },
            };

            var launch = ((HolderCli)fake.Cli).ReviewerLaunch(spec)!;

            var config = (JsonObject)AiflowJson.Read(JsonRead.Str(launch["env"]![OpencodeCli.ConfigVariable]))!;
            Assert.Equal("Acme", JsonRead.Str(config["provider"]!["acme"]!["name"]));
            Assert.NotNull(config["agent"]!["aiflow-reviewer"]);
        }
        finally
        {
            Opencode.ForgetMajors();
        }
    }

    [Fact]
    public void A_fixed_launch_survives_a_message_and_a_continue()
    {
        try
        {
            var fake = Fake();
            var cli = (HolderCli)fake.Cli;
            var sid = Reviewer(fake);
            var config = ((OpencodeCli)cli).ConfigPath(sid);
            var written = File.ReadAllText(config);

            Assert.Equal(sid, cli.Send(sid, "and this file?", "panel").Sid);
            Assert.Equal(sid, cli.Continue(sid).Sid);

            Assert.Equal(2, fake.Turns.Count);
            foreach (var launch in fake.Turns.Select(t => t["launch"]!))
            {
                Assert.Equal(("aiflow-reviewer", "m/x", config),
                    (JsonRead.Str(launch["agent"]), JsonRead.Str(launch["model"]), JsonRead.Str(launch["env"]![OpencodeCli.ConfigVariable])));
                Assert.Equal(HolderCli.DefaultIdleMinutes, JsonRead.Int(launch["idle_minutes"]));
            }

            Assert.Equal(written, File.ReadAllText(config)); // never the config of a normal session, which may write
        }
        finally
        {
            Opencode.ForgetMajors();
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void A_message_continues_a_failed_session(bool holderLives)
    {
        try
        {
            var fake = Fake();
            fake.KeepHolder = true;
            var cli = (HolderCli)fake.Cli;
            var sid = Reviewer(fake);
            cli.Send(sid, "go", "queue");
            if (!holderLives)
            {
                cli.Close(sid);
            }

            HostedSessions.Update(sid, r =>
            {
                r["status"] = HostedSessions.Failed;
                r["error"] = "API Error: Connection refused";
            }, fake.Seams.Home);

            Assert.Equal(sid, cli.Send(sid, "again", "panel").Sid);
            Assert.Equal(["go", "again"], fake.Turns.Select(t => JsonRead.Str(t["prompt"])));
            Assert.Null(JsonRead.AsString(HostedSessions.Read(sid, fake.Seams.Home)!["error"]));
        }
        finally
        {
            Opencode.ForgetMajors();
        }
    }

    [Fact]
    public void Close_ends_a_live_holder_and_keeps_the_session()
    {
        try
        {
            var fake = Fake();
            fake.KeepHolder = true;
            var cli = (HolderCli)fake.Cli;
            var sid = Reviewer(fake);
            cli.Send(sid, "go", "queue");
            Assert.True(cli.Live(HostedSessions.Read(sid, fake.Seams.Home)!));

            Assert.Equal((true, null), cli.Close(sid));
            Assert.Equal("close", JsonRead.Str(Assert.Single(fake.Channel)["cmd"]));
            Assert.False(cli.Live(HostedSessions.Read(sid, fake.Seams.Home)!));

            Assert.Equal((true, null), cli.Close(sid)); // already closed: nothing to send
            Assert.Single(fake.Channel);
        }
        finally
        {
            Opencode.ForgetMajors();
        }
    }

    [Fact]
    public void A_resume_takes_the_model_of_the_settings_unless_the_user_chose_one_for_the_session()
    {
        try
        {
            var fake = Fake();
            var cli = (HolderCli)fake.Cli;
            LaunchSpec With(string model, string effort) => new() { Cwd = _env.Dir, Model = model, Effort = effort };
            (string? Model, string? Variant) Launched() =>
                (JsonRead.AsString(fake.Turns[^1]["launch"]!["model"]), JsonRead.AsString(fake.Turns[^1]["launch"]!["variant"]));
            var sid = HostedSessions.NewSid("opencode");
            HostedSessions.Write(new JsonObject
            {
                ["sid"] = sid,
                ["tool"] = "opencode",
                ["cwd"] = _env.Dir,
                ["status"] = HostedSessions.Idle,
                ["model"] = "acme/one",
                ["effort"] = "low",
            }, fake.Seams.Home);

            Assert.Equal(sid, cli.Resume(sid, "go", With("acme/two", "medium")).Sid);
            Assert.Equal(("acme/two", "medium"), Launched());

            Assert.Equal((true, null), cli.Model(sid, "acme/three", "high", "why"));
            Assert.Equal(sid, cli.Resume(sid, "go on", With("acme/two", "medium")).Sid);
            Assert.Equal(("acme/three", "high"), Launched());

            // the default of the CLI is a choice too
            Assert.Equal((true, null), cli.Model(sid, "", "", "why"));
            Assert.Equal(sid, cli.Resume(sid, "go on", With("acme/two", "medium")).Sid);
            Assert.Equal((null, null), Launched());
        }
        finally
        {
            Opencode.ForgetMajors();
        }
    }

    [Fact]
    public void The_version_of_opencode_is_asked_again_after_its_program_changes()
    {
        Opencode.ForgetMajors();
        var exe = Program("opencode");
        var version = "1.19.5";
        var asked = 0;
        ProcessResult Run(IReadOnlyList<string> cmd, string? cwd, int timeout, IReadOnlyDictionary<string, string>? env)
        {
            asked++;
            return new ProcessResult(cmd, 0, version + "\n", string.Empty);
        }

        try
        {
            Assert.Equal(1, Opencode.Major(exe, Run));
            Assert.Equal(1, Opencode.Major(exe, Run));
            Assert.Equal(1, asked); // cached while the program is the same

            version = "opencode v2.2.0";
            File.SetLastWriteTimeUtc(exe, File.GetLastWriteTimeUtc(exe).AddMinutes(5)); // updated in place

            Assert.Equal(2, Opencode.Major(exe, Run));
            Assert.Equal("2.2.0", Opencode.Version(exe, Run));
            Assert.Equal(2, asked);
        }
        finally
        {
            Opencode.ForgetMajors();
        }
    }
}
