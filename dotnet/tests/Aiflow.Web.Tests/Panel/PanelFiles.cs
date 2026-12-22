using System.Net;
using Aiflow.Server.Panel;

namespace Aiflow.Server.Tests.Panel;

/// <summary>The files that the panel page loads.</summary>
public static class PanelFiles
{
    /// <summary>Addresses of the page that the panel had before its build: nothing answers there.</summary>
    public static TheoryData<string> OldPaths =>
        ["/fonts/inter-variable.woff2", "/vendor/xterm.js", "/css/base.css", "/js/main.js", "/terminal/vendor/xterm.js", "/terminal/js/main.js"];

    /// <summary>Every file of the page and every licence is served without a sign-in: its bytes, its type and its cache.</summary>
    public static async Task AssertServedAsync(HttpClient client)
    {
        var panel = PanelAssets.Load("en");
        Assert.Contains("OFL-Inter.txt", panel.Licenses.Keys);
        Assert.Contains("LICENSE-svelte.txt", panel.Licenses.Keys);
        Assert.Contains("LICENSE-xterm-xterm.txt", panel.Licenses.Keys);
        foreach (var (name, bytes) in panel.Assets)
        {
            await AssertFileAsync(client, "/assets/" + name, bytes, "public, max-age=31536000, immutable");
        }

        foreach (var (name, bytes) in panel.Licenses)
        {
            await AssertFileAsync(client, "/licenses/" + name, bytes, "public, max-age=86400");
        }
    }

    private static async Task AssertFileAsync(HttpClient client, string path, byte[] bytes, string cache)
    {
        var response = await client.GetAsync(path);

        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{path}: {response.StatusCode}");
        var type = Path.GetExtension(path) switch
        {
            ".js" => "text/javascript; charset=utf-8",
            ".css" => "text/css; charset=utf-8",
            ".woff2" => "font/woff2",
            ".txt" => "text/plain; charset=utf-8",
            _ => "a type for this extension",
        };
        Assert.Equal(type, response.Content.Headers.ContentType!.ToString());
        Assert.Equal(cache, string.Join(", ", response.Headers.GetValues("Cache-Control")));
        Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
    }
}
