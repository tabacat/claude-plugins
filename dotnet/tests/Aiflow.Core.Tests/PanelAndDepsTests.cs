using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>
/// The helpers the queue and the panel share: <c>Deps</c>, <c>Goals</c>, <c>ServeFile.View</c> and <c>PanelLinks</c>.
/// They set <c>AIFLOW_HOME</c>, so the class runs alone with the other tests of process state.
/// </summary>
[Collection(LanguageCollection.Name)]
public sealed class PanelAndDepsTests : IDisposable
{
    private readonly TempEnv _env = new();
    private readonly TempProject _p = new();

    public void Dispose()
    {
        _p.Dispose();
        _env.Dispose();
    }

    [Theory]
    [InlineData("a", null, "a")]
    [InlineData("p/a", "p", "a")]
    [InlineData("/a", null, "a")]
    [InlineData("p/", "p", "")]
    [InlineData("a/b/c", "a/b", "c")]
    public void SplitDepTakesTheProjectBeforeTheLastSlash(string dep, string? project, string id) =>
        Assert.Equal((project, id), Deps.SplitDep(dep));

    [Fact]
    public void WaitingDepsNamesOwnAndNeighbourTasksThatAreNotFinished()
    {
        var lib = Path.Combine(_p.Tmp, "lib");
        AiflowJson.Write(Path.Combine(lib, ".aiflow", "config.json"), new JsonObject());
        AiflowJson.Write(Path.Combine(_env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = _p.Root }, new JsonObject { ["root"] = lib }),
        });
        var other = new Store(lib);
        other.SaveTask(new JsonObject { ["id"] = "x", ["state"] = "planning" });
        other.SaveTask(new JsonObject { ["id"] = "y", ["state"] = "merged" });
        var byId = new Dictionary<string, JsonObject>
        {
            ["a"] = new() { ["id"] = "a", ["state"] = "in_review" },
            ["b"] = new() { ["id"] = "b", ["state"] = "merged" },
            ["c"] = new() { ["id"] = "c", ["state"] = "cancelled" },
        };
        var t = new JsonObject
        {
            ["id"] = "t",
            ["direct"] = true, // a task without a plan: it waits for the merge (and publish)
            ["depends_on"] = new JsonArray("a", "b", "c", "lib/x", "lib/y", "gone/z"),
            ["deps_checked"] = new JsonObject { ["lib/y"] = new JsonObject { ["note"] = "not published" } },
        };

        Assert.Equal(["lib"], Deps.Neighbours(_p.Root).Keys);
        var cancelled = Lang.L(" (снята)", " (cancelled)");
        Assert.Equal(["a", "c" + cancelled, "lib/x", "lib/y (not published)", "gone/z" + cancelled],
            Deps.WaitingDeps(_p.Store, t, byId));
        t["deps_published"] = new JsonArray("lib/y");
        Assert.DoesNotContain("lib/y (not published)", Deps.WaitingDeps(_p.Store, t, byId));
    }

    [Theory]
    [InlineData("task", null, false, "new", true)]
    [InlineData("ask", null, false, "new", true)]
    [InlineData("discuss", null, false, "new", true)]
    [InlineData("goal", null, false, "new", false)]
    [InlineData("session", null, false, "new", false)]
    [InlineData("task", true, false, "new", false)]
    [InlineData("task", null, true, "new", false)]
    [InlineData("task", null, false, "approved", false)]
    public void WaitingDepsUsesTheGateOfTheTask(string kind, bool? direct, bool waitMerge, string state, bool early)
    {
        var lib = Path.Combine(_p.Tmp, "lib");
        AiflowJson.Write(Path.Combine(lib, ".aiflow", "config.json"), new JsonObject());
        AiflowJson.Write(Path.Combine(_env.AiflowHome, "projects.json"), new JsonObject
        {
            ["projects"] = new JsonArray(new JsonObject { ["root"] = _p.Root }, new JsonObject { ["root"] = lib }),
        });
        new Store(lib).SaveTask(new JsonObject { ["id"] = "x", ["state"] = "in_review" });
        var byId = new Dictionary<string, JsonObject>
        {
            ["a"] = new() { ["id"] = "a", ["state"] = "in_review" },
            ["b"] = new() { ["id"] = "b", ["state"] = "in_progress" },
            ["c"] = new() { ["id"] = "c", ["state"] = "ready" },
        };
        var t = new JsonObject
        {
            ["id"] = "t",
            ["kind"] = kind,
            ["state"] = state,
            ["depends_on"] = new JsonArray("a", "b", "c", "lib/x"),
        };
        if (direct is not null)
        {
            t["direct"] = direct;
        }

        if (waitMerge)
        {
            t["deps_wait_merge"] = true;
        }

        Assert.Equal(early, Deps.PlansEarly(t));
        Assert.Equal(early ? new[] { "b" } : ["a", "b", "c", "lib/x"], Deps.WaitingDeps(_p.Store, t, byId));
        Assert.False(Deps.ReachedReview(_p.Store, t, byId));
        byId["b"] = new() { ["id"] = "b", ["state"] = "ready" };
        Assert.True(Deps.ReachedReview(_p.Store, t, byId));
    }

    [Fact]
    public void GoalRoundsTakeTheTaskSettingThenTheProjectsThenTenPlusTheExtraRounds()
    {
        Assert.Equal(10, Goals.Rounds(new JsonObject(), new JsonObject()));
        Assert.Equal(4, Goals.Rounds(new JsonObject(), new JsonObject { ["goal_max_rounds"] = 4 }));
        Assert.Equal(7, Goals.Rounds(new JsonObject { ["goal_max_rounds"] = 5, ["goal_extra_rounds"] = 2 },
            new JsonObject { ["goal_max_rounds"] = 4 }));
    }

    [Fact]
    public void ServeViewGivesEachProcessWithItsLife()
    {
        var at = Time.Iso();
        AiflowJson.Write(ServeFile.ServePath(_p.Store, "t"), new JsonObject
        {
            ["web"] = new JsonObject
            {
                ["pid"] = Environment.ProcessId,
                ["at"] = at,
                ["url"] = "http://127.0.0.1:5000/",
                ["port"] = 5000,
                ["status"] = "running",
            },
            ["api"] = new JsonObject { ["pid"] = 999_999_999, ["port"] = 5001, ["status"] = "running" },
        });
        var view = ServeFile.View(_p.Store, "t");
        Assert.Equal(["web", "api"], view.Select(v => JsonRead.Str(v["name"])));
        Assert.True((bool)view[0]["alive"]!);
        Assert.Equal("http://127.0.0.1:5000/", JsonRead.Str(view[0]["url"]));
        Assert.False((bool)view[1]["alive"]!);
        Assert.Null(view[1]["url"]);
        Assert.Equal(at, JsonRead.Str(view[0]["at"]));
        Assert.Null(view[1]["at"]);
        Assert.Empty(ServeFile.View(_p.Store, "none"));
    }

    [Fact]
    public void ProjectKeyIsTheStartOfTheSha1OfTheResolvedRoot()
    {
        // the first 10 hex digits of SHA-1 over the full path in UTF-8; on Windows in lower case with backslashes
        if (OperatingSystem.IsWindows())
        {
            Assert.Equal("2cc117b49c", PanelLinks.ProjectKey(@"C:\Work\Repo"));
            Assert.Equal("2cc117b49c", PanelLinks.ProjectKey("c:/work/repo"));
        }
        else
        {
            Assert.Equal("0073b113cd", PanelLinks.ProjectKey("/work/Repo"));
        }
    }

    [Fact]
    public void TaskOpenUrlOpensThePanelOrTheService()
    {
        Assert.Equal("http://127.0.0.1:8765/#open=fix-it&project=abc", PanelLinks.TaskOpenUrl("abc", "fix-it", "http://127.0.0.1:8765/", app: false));
        Assert.Equal("aiflow://open?id=fix-it&project=abc", PanelLinks.TaskOpenUrl("abc", "fix-it", "http://127.0.0.1:8765/", app: true));
        Assert.Equal("aiflow://open?id=a+b%2Fc&project=k", PanelLinks.TaskOpenUrl("k", "a b/c", "http://x/", app: true));
        Assert.Equal(string.Empty, PanelLinks.TaskOpenUrl("abc", "fix-it", string.Empty, app: true));
    }

    [Fact]
    public void ChatOpenUrlOpensTheChatOfAProject() =>
        Assert.Equal("http://127.0.0.1:8765/#chat=1&project=a%26b", PanelLinks.ChatOpenUrl("a&b", "http://127.0.0.1:8765/"));

    [Fact]
    public void PanelUrlComesFromTheLockOfTheRunningServiceAndItsInfo()
    {
        var links = new PanelLinksProvider();
        Assert.Equal(string.Empty, links.PanelUrl());
        Assert.False(links.ProtocolRegistered()); // no command to compare with

        var lockPath = Path.Combine(_env.AiflowHome, "service.lock");
        AiflowJson.Write(lockPath, new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = Time.Iso() });
        AiflowJson.Write(Path.Combine(_env.AiflowHome, "service.json"), new JsonObject { ["pid"] = 999_999_999, ["port"] = 8765 });
        Assert.Equal(string.Empty, links.PanelUrl()); // the info of another service

        AiflowJson.Write(Path.Combine(_env.AiflowHome, "service.json"), new JsonObject { ["pid"] = Environment.ProcessId, ["port"] = 8765 });
        Assert.Equal("http://127.0.0.1:8765/", links.PanelUrl());

        AiflowJson.Write(lockPath, new JsonObject { ["pid"] = 999_999_999 });
        Assert.Equal(string.Empty, links.PanelUrl()); // the service is gone
    }
}
