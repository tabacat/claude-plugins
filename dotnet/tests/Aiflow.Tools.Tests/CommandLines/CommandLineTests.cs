using System.Text.Json.Nodes;

namespace Aiflow.Tools.Tests.CommandLines;

/// <summary>
/// The command lines of both engines are the same: the program, the arguments, the folder, the time limit and the
/// variables a call sets. <c>command_lines.py</c> records the calls of the Python tools with a fake <c>run</c>; this
/// test runs the same cases with <see cref="RecordingRunner"/>. Without Python the test is skipped; with
/// <c>AIFLOW_REQUIRE_PYTHON=1</c> (CI) it fails instead.
/// </summary>
[Collection(ProcessStateCollection.Name)]
public sealed class CommandLineTests : IDisposable
{
    private static readonly string[] EnvKeys = ["GH_TOKEN", "PATH", "GIT_TERMINAL_PROMPT"];
    private static readonly string Sha = new('a', 40);

    private readonly string _tmp = Path.Combine(Path.GetTempPath(), "aiflow-cmdlines-" + Guid.NewGuid().ToString("N"));

    public CommandLineTests() => Directory.CreateDirectory(Path.Combine(_tmp, "root"));

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tmp, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [SkippableFact]
    public void CommandLinesAreTheSameAsInPython()
    {
        if (TestPython.Command is null)
        {
            Assert.False(TestPython.Required, TestPython.MissingInCi);
            Skip.If(true, "no Python 3.10+");
        }

        var root = Path.Combine(_tmp, "root");
        var missing = Path.Combine(_tmp, "gone");
        var driver = Path.Combine(AppContext.BaseDirectory, "CommandLines", "command_lines.py");
        var r = ProcessRunner.RunTree([.. TestPython.Command!, driver, root, missing], timeoutSeconds: 120,
            env: TestPython.DriverEnvironment(Path.Combine(_tmp, "home")));
        Assert.True(r.ExitCode == 0, r.Stderr);
        var python = PyJson.Parse(r.Stdout)!.AsObject();
        var dotnet = Record(root, missing);
        Assert.Equal(python.Select(p => p.Key), dotnet.Select(p => p.Key));
        foreach (var (name, calls) in dotnet)
        {
            Assert.Equal(name + ": " + PyJson.Line(python[name]), name + ": " + PyJson.Line(calls));
        }
    }

    /// <summary>The same answers as <c>answer</c> of <c>command_lines.py</c>.</summary>
    private static ProcessResult Answer(RecordedCall call)
    {
        var cmd = call.Cmd;
        var stdout = cmd.Contains("nameWithOwner") ? "acme/webshop\n"
            : cmd.Skip(1).Take(2).SequenceEqual(["auth", "token"]) ? "tok\n"
            : cmd.Contains("--version") ? "opencode v2.2.0\n"
            : cmd.Contains("ls-remote") ? $"{Sha}\tHEAD\n"
            : cmd.Contains("agents") ? "[]"
            : string.Empty;
        return RecordingRunner.Result(call, stdout: stdout);
    }

    private static JsonObject Record(string root, string missing)
    {
        var runner = new RecordingRunner(Answer);
        var claude = new Claude(root, "claude", runner, ClaudeEnv.Env());
        var gh = new GH(root, "gh", runner, _ => { });
        static string Need(string name) => name;
        var cases = new (string Name, Action Run)[]
        {
            ("claude agents", () => claude.Agents()),
            ("claude launch, all options", () => claude.Launch("aiflow:worker", "worker: a", "go", model: "opus", effort: "high",
                mode: "acceptEdits", worktree: "a", window: 200000, system: "be brief")),
            ("claude launch, no options", () => claude.Launch("aiflow:session", "session: a", null)),
            ("claude resume, all options", () => claude.Resume("uuid-1", "continue", mode: "auto", cwd: missing, model: "opus",
                effort: "low", window: 100000, name: "worker: a")),
            ("claude resume, in a folder", () => claude.Resume("uuid-2", "go on", cwd: root)),
            ("claude logs", () => claude.Logs("s1")),
            ("claude stop", () => claude.Stop("s1")),
            ("claude rm", () => claude.Rm("s1")),
            ("gh pr", () => gh.Pr(5, "state,body")),
            ("gh prefetch", () => gh.Prefetch([2, 1, 0])),
            ("gh lines batch", () => gh.LinesBatch([3])),
            ("gh behind", () => gh.Behind("master", "ai/x")),
            ("gh pr files", () => gh.PrFiles(5)),
            ("gh add label", () => gh.AddLabel(1, "plan-approved")),
            ("gh create label", () => gh.CreateLabel("ai-review")),
            ("gh remove label", () => gh.RemoveLabel(1, "ai-review")),
            ("gh repo url", () => gh.RepoUrl()),
            ("gh push runs", () => gh.PushRuns("master")),
            ("gh runners", () => gh.Runners()),
            ("gh infra failure", () => gh.InfraFailure(7)),
            ("gh infra jobs", () => gh.InfraJobs(7)),
            ("gh rerun failed", () => gh.RerunFailed(7)),
            ("gh failed log", () => gh.FailedLog(7)),
            ("gh repo", () => GH.GhRepo(root, run: runner, need: Need, sleep: _ => { })),
            ("gh token", () =>
            {
                GhAccount.ForgetTokens();
                GhAccount.Token("octo", runner);
            }),
            ("opencode major", () =>
            {
                Opencode.ForgetMajors();
                Opencode.Major("opencode", runner);
            }),
            ("latest commit", () => PluginUpdate.LatestCommit("acme/webshop", runner, Need)),
            ("update plugin", () => PluginUpdate.UpdatePlugin("acme-market", run: runner, need: Need)),
            ("attach running, windows", () => AttachProbe.Running("abc12345", runner, windows: true)),
            ("attach running, posix", () => AttachProbe.Running("abc12345", runner, windows: false)),
        };
        var result = new JsonObject();
        foreach (var (name, run) in cases)
        {
            var before = runner.Calls.Count;
            run();
            result[name] = new JsonArray([.. runner.Calls.Skip(before).Select(Call)]);
        }

        return result;
    }

    private static JsonNode Call(RecordedCall call)
    {
        JsonObject? env = null;
        if (call.Env is not null)
        {
            env = [];
            var upper = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var (key, value) in call.Env)
            {
                upper[key] = value;
            }

            foreach (var key in EnvKeys.Where(upper.ContainsKey))
            {
                // a token is compared by its presence only, so that a failing test does not print it
                env[key] = key == "GH_TOKEN" ? "set" : upper[key];
            }
        }

        return new JsonObject
        {
            ["argv"] = new JsonArray([.. call.Cmd.Select(a => (JsonNode)a)]),
            ["cwd"] = call.Cwd,
            ["timeout"] = call.Timeout,
            ["env"] = env,
        };
    }
}
