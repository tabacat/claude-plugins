using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Aiflow.Server.Audit;
using Microsoft.Extensions.DependencyInjection;

namespace Aiflow.Server.Tests;

public sealed class AuditTests : IDisposable
{
    private readonly AiflowFactory _factory = new();

    public void Dispose() => _factory.Dispose();

    [Fact]
    public async Task Sign_in_writes_login_entry_with_allowed_flag()
    {
        var alice = await _factory.SignInAsync("alice", "aiflow");
        _ = await _factory.SignInAsync("bob");

        var page = await alice.GetFromJsonAsync<JsonElement>("/api/audit");
        var entries = page.GetProperty("entries").EnumerateArray().ToList();

        var bob = Assert.Single(entries, e => e.GetProperty("actor").GetString() == "bob");
        Assert.Equal("login", bob.GetProperty("action").GetString());
        Assert.False(bob.GetProperty("details").GetProperty("allowed").GetBoolean());

        var login = Assert.Single(entries, e => e.GetProperty("actor").GetString() == "alice");
        Assert.Equal("login", login.GetProperty("action").GetString());
        Assert.True(login.GetProperty("details").GetProperty("allowed").GetBoolean());
        Assert.EndsWith("Z", login.GetProperty("at").GetString(), StringComparison.Ordinal);
        Assert.True(login.GetProperty("id").GetInt64() > 0);

        // Newest first.
        Assert.Equal("bob", entries[0].GetProperty("actor").GetString());
        Assert.Equal(JsonValueKind.Null, page.GetProperty("next").ValueKind);

        // The vendored panel reads "rows": keep the alias so the panel/API contract cannot regress.
        Assert.Equal(entries.Count, page.GetProperty("rows").GetArrayLength());
    }

    [Fact]
    public async Task Logout_writes_entry()
    {
        var client = await _factory.SignInAsync("alice", "aiflow");
        var token = (await client.GetFromJsonAsync<JsonElement>("/api/session")).GetProperty("token").GetString();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/logout");
        request.Headers.Add("X-Aiflow-Token", token);
        Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(request)).StatusCode);

        var reader = await _factory.SignInAsync("reader", "aiflow");
        var entries = (await reader.GetFromJsonAsync<JsonElement>("/api/audit")).GetProperty("entries").EnumerateArray().ToList();

        var logout = Assert.Single(entries, e => e.GetProperty("action").GetString() == "logout");
        Assert.Equal("alice", logout.GetProperty("actor").GetString());
        Assert.Equal(JsonValueKind.Null, logout.GetProperty("details").ValueKind);
    }

    [Fact]
    public async Task Audit_pages_with_before_limit_and_next()
    {
        var client = await _factory.SignInAsync("alice", "aiflow");
        using (var scope = _factory.Services.CreateScope())
        {
            var audit = scope.ServiceProvider.GetRequiredService<AuditLog>();
            for (var i = 0; i < 4; i++)
            {
                await audit.WriteAsync("system", "test", new { i }, "10.0.0.1");
            }
        }

        // 5 entries: login + 4 test entries.
        var ids = new List<long>();
        string url = "/api/audit?limit=2";
        while (true)
        {
            var page = await client.GetFromJsonAsync<JsonElement>(url);
            var entries = page.GetProperty("entries").EnumerateArray().ToList();
            Assert.InRange(entries.Count, 1, 2);
            ids.AddRange(entries.Select(e => e.GetProperty("id").GetInt64()));

            var next = page.GetProperty("next");
            if (next.ValueKind == JsonValueKind.Null)
            {
                break;
            }

            Assert.Equal(entries[^1].GetProperty("id").GetInt64(), next.GetInt64());
            url = $"/api/audit?limit=2&before={next.GetInt64()}";
        }

        Assert.Equal(5, ids.Count);
        Assert.Equal(ids.OrderByDescending(x => x), ids);

        var newest = (await client.GetFromJsonAsync<JsonElement>("/api/audit?limit=1")).GetProperty("entries")[0];
        Assert.Equal("test", newest.GetProperty("action").GetString());
        Assert.Equal("10.0.0.1", newest.GetProperty("ip").GetString());
        Assert.Equal(3, newest.GetProperty("details").GetProperty("i").GetInt32());
    }

    [Theory]
    [InlineData("limit=0", 1)]
    [InlineData("limit=1000", 3)]
    public async Task Audit_limit_is_clamped(string query, int expected)
    {
        var client = await _factory.SignInAsync("alice", "aiflow");
        _ = await _factory.SignInAsync("bob", "aiflow");
        _ = await _factory.SignInAsync("carol", "aiflow");

        var page = await client.GetFromJsonAsync<JsonElement>("/api/audit?" + query);

        Assert.Equal(expected, page.GetProperty("entries").GetArrayLength());
    }

    [Theory]
    [InlineData("limit=abc")]
    [InlineData("before=abc")]
    [InlineData("before=-1")]
    [InlineData("before=0")]
    public async Task Audit_rejects_invalid_parameters(string query)
    {
        var client = await _factory.SignInAsync("alice", "aiflow");

        var response = await client.GetAsync("/api/audit?" + query);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("bad_request", body.GetProperty("error").GetString());
    }
}
