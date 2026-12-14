using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Service.Tests;

/// <summary>
/// The routes of the local panel with the real tools of the service: the transcripts (<c>test_transcript.py</c>), the
/// version (<c>test_version_update.py</c>), the chat interface and the webhook of a source (<c>test_events.py</c>).
/// </summary>
public sealed class PanelRoutesTests : PanelCase
{
    private const string Sid = "11111111-2222-3333-4444-555555555555";

    private static string Line(string kind, JsonNode content, JsonObject? extra = null)
    {
        var o = new JsonObject
        {
            ["type"] = kind,
            ["timestamp"] = "2026-12-07T10:00:00Z",
            ["message"] = new JsonObject { ["role"] = kind, ["content"] = content },
        };
        foreach (var (k, v) in extra ?? [])
        {
            o[k] = v?.DeepClone();
        }

        return PyJson.Line(o);
    }

    private async Task<(WebApplication App, HttpClient Client)> StartAsync(Func<IEnumerable<string>>? roots = null, ServiceHost? host = null)
    {
        var app = PanelHost.Build("tok", 0, service: true, roots ?? (() => [Root]), TimeProvider.System, host ?? new ServiceHost(Seams));
        await app.StartAsync();
        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return (app, new HttpClient { BaseAddress = new Uri(address) });
    }

    private static async Task<(HttpStatusCode Status, JsonElement Json)> GetAsync(HttpClient client, string path, string? token = "tok")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (token is not null)
        {
            request.Headers.Add(LocalAuth.TokenHeader, token);
        }

        using var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, JsonDocument.Parse(text.Length > 0 ? text : "{}").RootElement.Clone());
    }

    private static List<string> Texts(JsonElement json) =>
        [.. json.GetProperty("messages").EnumerateArray().Select(m => m.GetProperty("text").GetString()!)];

    [Fact]
    public async Task Transcript_needs_the_panel_token_and_a_session_of_the_task()
    {
        Env.Transcript($"{Sid}.jsonl", string.Join("\n",
            Line("user", "aiflow task a: сделай вход"),
            Line("assistant", new JsonArray(new JsonObject { ["type"] = "text", ["text"] = "Вопрос: какой провайдер?" })),
            "не json",
            Line("user", "Authelia")) + "\n");
        Add("a", Json($$$"""
            {"sessions": {
              "planner": [{"id": "p1", "session_id": "{{{Sid}}}","started_at": "2026-12-07T10:00:00+00:00", "model": "opus"}],
              "worker": [{"id": "w1", "session_id": null, "started_at": "2026-12-07T11:00:00+00:00"}]}}
            """));
        var (app, client) = await StartAsync();
        await using var _ = app;
        using var __ = client;
        var path = $"/api/transcript?project={Key}&id=a&sid=";

        var (code, data) = await GetAsync(client, path + "p1");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal(["aiflow task a: сделай вход", "Вопрос: какой провайдер?", "Authelia"], Texts(data));
        Assert.Equal(("opus", true), (data.GetProperty("model").GetString(), data.GetProperty("found").GetBoolean()));
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(client, path + "p1", token: null)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(client, path + "p1", token: "wrong")).Status);
        var other = await GetAsync(client, path + "other");
        Assert.Equal((HttpStatusCode.NotFound, "нет такой сессии у задачи"), (other.Status, other.Json.GetProperty("error").GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(client, $"/api/transcript?project={Key}&id=zzz&sid=p1")).Status);
    }

    [Fact]
    public async Task Transcript_of_a_reviewer_session()
    {
        Add("a");
        Directory.CreateDirectory(Path.Combine(Store.Runs, "a"));
        PyJson.Write(Path.Combine(Store.Runs, "a", "reviewer.json"), Json("""
            {"runs": [{"at": "2026-12-08T17:00:00+00:00", "session": "ses_1", "model": "opencode/gpt-5", "kind": "code"}]}
            """));
        Directory.CreateDirectory(Path.GetDirectoryName(OpencodeMessages.Db())!);
        using (var con = new SqliteConnection($"Data Source={OpencodeMessages.Db()};Pooling=False"))
        {
            con.Open();
            using var create = con.CreateCommand();
            create.CommandText = """
                create table session_message (session_id text, seq integer, type text, time_created integer, data text);
                insert into session_message values ('ses_1', 0, 'user', 1796749284988, '{"text": "Review PR #1"}'),
                  ('ses_1', 1, 'assistant', 1796749284989, '{"content": [{"type": "text", "text": "looks fine"}]}');
                """;
            create.ExecuteNonQuery();
        }

        var (app, client) = await StartAsync();
        await using var _ = app;
        using var __ = client;

        var (code, data) = await GetAsync(client, $"/api/transcript?project={Key}&id=a&sid=ses_1");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal(["Review PR #1", "looks fine"], Texts(data));
        Assert.Equal(("reviewer", "gpt-5", true),
            (data.GetProperty("name").GetString(), data.GetProperty("model").GetString(), data.GetProperty("found").GetBoolean()));
    }

    [Fact]
    public async Task Transcript_of_a_subagent()
    {
        var call = Line("assistant", new JsonArray(new JsonObject
        {
            ["type"] = "tool_use",
            ["id"] = "toolu_1",
            ["name"] = "Agent",
            ["input"] = new JsonObject { ["description"] = "Find the HTTP path", ["subagent_type"] = "Explore" },
        })) + "\n";
        Env.Transcript("s-old.jsonl", call);
        Env.Transcript("s-new.jsonl", call);
        Env.Transcript("s-old/subagents/agent-a1b2c3d4.jsonl",
            Line("user", "where is the HTTP path") + "\n" + Line("assistant", "Found: Http.cs") + "\n");
        Env.Transcript("s-old/subagents/agent-a1b2c3d4.meta.json", """{"agentType": "Explore", "toolUseId": "toolu_1"}""");
        Add("a", Json("""
            {"sessions": {"worker": [{"id": "w1", "session_id": "s-old"}, {"id": "w2", "session_id": "s-new"}]}}
            """));
        var (app, client) = await StartAsync();
        await using var _ = app;
        using var __ = client;

        var (code, data) = await GetAsync(client, $"/api/transcript?project={Key}&id=a&sid=w2&agent=a1b2c3d4");

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal(("a1b2c3d4", true, 2), (data.GetProperty("agent").GetString(), data.GetProperty("found").GetBoolean(),
            data.GetProperty("total").GetInt32()));
        Assert.Equal("Found: Http.cs", Texts(data)[^1]);
    }

    [Fact]
    public async Task Api_version_answers_with_no_projects()
    {
        Seams = Seams with
        {
            VersionInfo = () => Json("""{"build": "abc", "marketplace": "m", "repo": "a/b", "commit_url": null, "reason": ""}"""),
        };
        var (app, client) = await StartAsync(roots: () => []);
        await using var _ = app;
        using var __ = client;

        var (code, data) = await GetAsync(client, "/api/version", token: null);

        Assert.Equal(HttpStatusCode.OK, code);
        Assert.Equal("abc", data.GetProperty("version").GetProperty("build").GetString());
        Assert.True(data.GetProperty("version").GetProperty("can_update").GetBoolean());
    }

    [Fact]
    public async Task Chat_interface_comes_from_the_mcp_server_of_the_service()
    {
        var (app, client) = await StartAsync();
        await using var _ = app;
        using var __ = client;

        var page = await client.GetStringAsync("/app-preview?view=tasks");
        var (code, data) = await GetAsync(client, "/app-data?view=tasks", token: null);

        Assert.Contains("f.srcdoc = \"", page, StringComparison.Ordinal);
        Assert.Contains("aiflow · просмотр интерфейса для чата", page, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.OK, code);
        // no service runs in the test: the tool answers with an error result, not with a failure of the route
        Assert.Equal(JsonValueKind.Array, data.GetProperty("content").ValueKind);
    }

    [Fact]
    public async Task Webhook_of_a_source_with_the_token_in_the_address()
    {
        new ServiceClient(clock: Clock).Register(Root);
        Add("live", Json("""{"kind": "session"}"""));
        // the agentation server of the MCP settings does not answer: the event is the toolbar's annotation
        int closed;
        using (var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp))
        {
            socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            closed = ((IPEndPoint)socket.LocalEndPoint!).Port;
        }

        PyJson.Write(Path.Combine(Env.ClaudeDir, ".claude.json"), Json($$$$"""
            {"mcpServers": {"agentation": {"command": "npx", "args": ["agentation-mcp", "server", "--http-url", "http://127.0.0.1:{{{{closed}}}}"]}}}
            """));
        var host = new ServiceHost(Seams);
        var (app, client) = await StartAsync(host: host);
        await using var _ = app;
        using var __ = client;
        var ms = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var body = $$$"""
            {"event": "annotation.add", "url": "http://localhost:5175/", "timestamp": {{{ms}}},
             "annotation": {"id": "A9", "comment": "шрифт крупнее", "timestamp": {{{ms + 1000}}}}}
            """;

        using var response = await client.PostAsync($"/api/notify?source=agentation&token={host.NotifyToken()}",
            new StringContent(body, Encoding.UTF8, "application/json"));
        var data = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("live", data.GetProperty("results")[0].GetProperty("task").GetString());
    }
}
