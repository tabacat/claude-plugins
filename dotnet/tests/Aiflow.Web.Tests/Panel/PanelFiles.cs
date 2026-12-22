using System.Net;
using System.Net.Http.Headers;

namespace Aiflow.Server.Tests.Panel;

/// <summary>
/// The files of the panel page, copied next to the tests (<c>plugin/</c>): the markup shell <c>ui.html</c>, its styles
/// <c>web/css/*.css</c> and its ES modules <c>web/js/*.js</c>.
/// </summary>
public static class PanelFiles
{
    private static string Root => Path.Combine(AppContext.BaseDirectory, "plugin");

    /// <summary>A file of the page by its served name: <c>ui.html</c>, <c>css/x.css</c> or <c>js/x.js</c>.</summary>
    public static string Read(string name) => File.ReadAllText(Path.Combine(Root, name == "ui.html" ? name : Path.Combine("web", name)));

    /// <summary>The folder of the modules, for a script that imports them.</summary>
    public static Uri ModuleRoot => new(Path.Combine(Root, "web", "js") + Path.DirectorySeparatorChar);

    /// <summary>The served names of every style and module (<c>css/x.css</c>, <c>js/x.js</c>), in ordinal order.</summary>
    public static IReadOnlyList<string> Names() => new[] { "css", "js" }
        .SelectMany(folder => Directory.GetFiles(Path.Combine(Root, "web", folder)).Select(f => $"{folder}/{Path.GetFileName(f)}"))
        .Order(StringComparer.Ordinal).ToList();

    /// <summary>The whole page: the shell, every style and every module. For a string that must be nowhere in the panel.</summary>
    public static string Whole() => string.Concat(new[] { "ui.html" }.Concat(Names()).Select(n => Read(n) + "\n"));

    /// <summary>
    /// Every style and module is served under <paramref name="prefix"/> (<c>/</c> or <c>/terminal/</c>) without sign-in: its
    /// bytes, its type, <c>no-cache</c> with a strong ETag that answers 304, and nosniff.
    /// </summary>
    public static async Task AssertServedAsync(HttpClient client, string prefix)
    {
        var names = Names();
        Assert.Contains("js/main.js", names);
        Assert.Contains("css/base.css", names);
        foreach (var name in names)
        {
            var response = await client.GetAsync(prefix + name);

            Assert.True(response.StatusCode == HttpStatusCode.OK, $"{prefix}{name}: {response.StatusCode}");
            var type = name.EndsWith(".css", StringComparison.Ordinal) ? "text/css; charset=utf-8" : "text/javascript; charset=utf-8";
            Assert.Equal(type, response.Content.Headers.ContentType!.ToString());
            Assert.True(response.Headers.CacheControl!.NoCache, name);
            Assert.Equal("nosniff", response.Headers.GetValues("X-Content-Type-Options").Single());
            var etag = response.Headers.ETag;
            Assert.NotNull(etag);
            Assert.False(etag.IsWeak, name);
            Assert.Equal(await File.ReadAllBytesAsync(Path.Combine(Root, "web", name)), await response.Content.ReadAsByteArrayAsync());

            using var again = new HttpRequestMessage(HttpMethod.Get, prefix + name);
            again.Headers.IfNoneMatch.Add(etag);
            var cached = await client.SendAsync(again);
            Assert.Equal(HttpStatusCode.NotModified, cached.StatusCode);
            Assert.Equal(etag, cached.Headers.ETag);
            Assert.Empty(await cached.Content.ReadAsByteArrayAsync());

            using var stale = new HttpRequestMessage(HttpMethod.Get, prefix + name);
            stale.Headers.IfNoneMatch.Add(new EntityTagHeaderValue("\"other\""));
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(stale)).StatusCode);
        }
    }
}
