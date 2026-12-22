using System.Net;
using Aiflow.Server.Tests.Nodes;
using Microsoft.Net.Http.Headers;

namespace Aiflow.Server.Tests;

/// <summary>The hub session of a user: 30 days from the sign-in, whatever the activity.</summary>
public sealed class SessionTests : IDisposable
{
    private readonly NodeTestHost _host = new();

    public void Dispose() => _host.Dispose();

    private static async Task<HttpStatusCode> SessionAsync(HttpClient user) => (await user.GetAsync("/api/session")).StatusCode;

    [Fact]
    public async Task The_cookie_outlives_the_browser_and_ends_after_30_days()
    {
        using var client = _host.HttpsClient();

        var response = await client.GetAsync("/test/signin?user=alice&groups=aiflow");

        var cookie = SetCookieHeaderValue.Parse(Assert.Single(
            response.Headers.GetValues("Set-Cookie"), c => c.StartsWith("__Host-aiflow=", StringComparison.Ordinal)));
        Assert.Equal(_host.Time.Now.AddDays(30), cookie.Expires);
    }

    [Fact]
    public async Task Activity_on_each_day_does_not_move_the_end_of_the_session()
    {
        using var user = await _host.UserAsync();
        for (var day = 1; day <= 29; day++)
        {
            _host.Time.Advance(TimeSpan.FromDays(1));
            Assert.Equal((day, HttpStatusCode.OK), (day, await SessionAsync(user)));
        }

        _host.Time.Advance(TimeSpan.FromDays(1) + TimeSpan.FromSeconds(1));

        Assert.Equal(HttpStatusCode.Unauthorized, await SessionAsync(user));
    }

    [Fact]
    public async Task The_next_sign_in_reads_the_groups_again()
    {
        using var user = await _host.UserAsync();
        _host.Time.Advance(TimeSpan.FromDays(31));
        Assert.Equal(HttpStatusCode.Unauthorized, await SessionAsync(user));

        await user.GetAsync("/test/signin?user=alice&groups=other");
        Assert.Equal(HttpStatusCode.Forbidden, await SessionAsync(user));

        await user.GetAsync("/test/signin?user=alice&groups=other,aiflow");
        Assert.Equal(HttpStatusCode.OK, await SessionAsync(user));
    }
}
