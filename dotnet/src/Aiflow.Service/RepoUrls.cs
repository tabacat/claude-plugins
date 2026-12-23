using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>
/// The repository addresses of the projects, kept in <c>repo_urls.json</c> of the home: <c>gh</c> is asked once for a
/// project. An address does not change in practice, and on a bad network gh with its retries takes up to a minute.
/// </summary>
public static class RepoUrls
{
    private static readonly object Gate = new();

    /// <summary>The kept address of the project; null when it is not known yet.</summary>
    public static string? Known(string root)
    {
        var known = Read()[RealPath.Pure(root)];
        return JsonRead.Truthy(known) ? JsonRead.Str(known) : null;
    }

    /// <summary>Keeps the address of the project.</summary>
    public static void Save(string root, string url)
    {
        var key = RealPath.Pure(root);
        lock (Gate)
        {
            var data = Read();
            if (!JsonRead.Truthy(data[key]) || JsonRead.Str(data[key]) != url)
            {
                data[key] = url;
                Directory.CreateDirectory(ServiceClient.Home());
                AiflowJson.Write(FilePath(), data);
            }
        }
    }

    private static string FilePath() => Path.Combine(ServiceClient.Home(), "repo_urls.json");

    private static JsonObject Read() => AiflowJson.Read(FilePath()) as JsonObject ?? [];
}
