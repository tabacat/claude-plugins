using System.Net;
using System.Text.Json;
using Aiflow.Server.Modes;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests.Local;

[Collection(LocalCollection.Name)]
public sealed class PanelLogTests() : LocalCase("en")
{
    private string LogFile => Path.Combine(Env.AiflowHome, PanelLogRoutes.FileName);

    private static Task<LocalHost> StartAsync(long? cap = null) => LocalHost.StartAsync(s =>
    {
        s.AddSingleton<Aiflow.Server.Modes.IProjectSource>(new FakeSource("real"));
        s.AddSingleton<Aiflow.Server.Modes.IActionTarget>(new FakeTarget());
        if (cap is { } max)
        {
            s.AddSingleton(new PanelLogOptions(max));
        }
    });

    [Fact]
    public async Task Lines_are_appended_with_the_service_time()
    {
        await using var host = await StartAsync();

        var reply = await host.SendAsync(HttpMethod.Post, "/api/panel-log", """{"lines":[{"ev":"bind","tab":"t|p|x","at":"fake"},{"ev":"exit","code":0}]}""");

        Assert.Equal(HttpStatusCode.NoContent, reply.Status);
        var lines = File.ReadAllLines(LogFile).Select(l => JsonDocument.Parse(l).RootElement).ToList();
        Assert.Equal(["bind", "exit"], lines.Select(l => l.GetProperty("ev").GetString()));
        Assert.All(lines, l => Assert.NotEqual("fake", l.GetProperty("at").GetString()));
        Assert.Equal("t|p|x", lines[0].GetProperty("tab").GetString());
    }

    [Fact]
    public async Task Wrong_token_writes_nothing()
    {
        await using var host = await StartAsync();

        var reply = await host.SendAsync(HttpMethod.Post, "/api/panel-log", """{"lines":[{"ev":"bind"}]}""", token: "wrong");

        Assert.Equal(HttpStatusCode.Forbidden, reply.Status);
        Assert.False(File.Exists(LogFile));
    }

    [Fact]
    public async Task Too_many_lines_or_too_big_a_body_is_413()
    {
        await using var host = await StartAsync();
        var many = "{\"lines\":[" + string.Join(",", Enumerable.Repeat("{\"ev\":\"x\"}", 201)) + "]}";
        var big = "{\"lines\":[{\"ev\":\"" + new string('a', 300 * 1024) + "\"}]}";

        var a = await host.SendAsync(HttpMethod.Post, "/api/panel-log", many);
        var b = await host.SendAsync(HttpMethod.Post, "/api/panel-log", big);

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, a.Status);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, b.Status);
        Assert.False(File.Exists(LogFile));
    }

    [Fact]
    public async Task Long_strings_are_cut()
    {
        await using var host = await StartAsync();

        await host.SendAsync(HttpMethod.Post, "/api/panel-log", "{\"lines\":[{\"ev\":\"" + new string('a', 5000) + "\"}]}");

        var line = JsonDocument.Parse(File.ReadAllLines(LogFile)[0]).RootElement;
        Assert.Equal(2000, line.GetProperty("ev").GetString()!.Length);
    }

    [Fact]
    public async Task The_file_rotates_at_the_cap()
    {
        await using var host = await StartAsync(cap: 100);
        var body = """{"lines":[{"ev":"first","pad":"0123456789012345678901234567890123456789012345678901234567890123456789"}]}""";

        await host.SendAsync(HttpMethod.Post, "/api/panel-log", body);
        await host.SendAsync(HttpMethod.Post, "/api/panel-log", """{"lines":[{"ev":"second"}]}""");

        Assert.Contains("first", File.ReadAllText(LogFile + ".1"), StringComparison.Ordinal);
        var current = File.ReadAllText(LogFile);
        Assert.Contains("second", current, StringComparison.Ordinal);
        Assert.DoesNotContain("first", current, StringComparison.Ordinal);
    }
}
