using System.Net;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

[Collection(LocalCollection.Name)]
public sealed class LocalSettingsTests() : LocalCase("en"), IDisposable
{
    private readonly TempProject _project = new();
    private readonly TempProject _uninitialized = new();

    public new void Dispose()
    {
        _project.Dispose();
        _uninitialized.Dispose();
        base.Dispose();
    }

    private Task<LocalHost> StartAsync(Dictionary<string, ActionHandler> handlers)
    {
        File.Delete(Path.Combine(_uninitialized.Root, ".aiflow", "config.json"));
        var projects = new LocalProjects(() => [_project.Root, _uninitialized.Root], TimeProvider.System, NoPanel.Instance);
        return LocalHost.StartAsync(s =>
        {
            s.AddSingleton<IProjectSource>(projects);
            s.AddSingleton<IActionTarget>(new LocalActions(handlers, projects));
        });
    }

    [Fact]
    public async Task Settings_of_a_known_project_are_not_ported_yet()
    {
        await using var host = await StartAsync([]);

        var reply = await host.GetAsync("/api/settings?project=" + PanelLinks.ProjectKey(_project.Root));

        LocalAssert.Error(reply, HttpStatusCode.NotImplemented, "action \"get_settings\" is not ported to .NET yet");
    }

    [Fact]
    public async Task Settings_run_get_settings_of_the_project_with_refresh()
    {
        var bodies = new List<string>();
        await using var host = await StartAsync(new Dictionary<string, ActionHandler>
        {
            ["get_settings"] = (store, body, origin) =>
            {
                bodies.Add(body.ToJsonString());
                return (200, new JsonObject { ["root"] = store!.Root, ["origin"] = origin });
            },
        });
        var key = PanelLinks.ProjectKey(_project.Root);

        var reply = await host.GetAsync($"/api/settings?project={key}&refresh=1");

        Assert.Equal(HttpStatusCode.OK, reply.Status);
        Assert.Equal(_project.Root, reply.Json.GetProperty("root").GetString());
        Assert.Equal("panel", reply.Json.GetProperty("origin").GetString());
        Assert.Equal($$"""{"action":"get_settings","project":"{{key}}","refresh":true}""", Assert.Single(bodies));
    }

    [Fact]
    public async Task Unknown_missing_or_uninitialized_project_is_404()
    {
        await using var host = await StartAsync([]);

        foreach (var query in new[] { "?project=0123456789", string.Empty, "?project=", "?project=" + PanelLinks.ProjectKey(_uninitialized.Root) })
        {
            LocalAssert.Error(await host.GetAsync("/api/settings" + query), HttpStatusCode.NotFound, "no such project");
        }
    }
}
