using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Tools;

/// <summary>PRs read through GraphQL (<c>PR_FIELDS_QUERY</c>, <c>check_from_graphql</c>, <c>pr_from_graphql</c> of <c>aiflow_tools.py</c>).</summary>
public static class PrGraphql
{
    /// <summary>
    /// <c>PR_FIELDS_QUERY</c>: the fields of one <c>pullRequest</c>. The comments carry <c>authorAssociation</c>, <c>id</c>
    /// and <c>url</c> as <c>gh pr view --json comments</c> gives them: only trusted authors reach the agents.
    /// </summary>
    public const string FieldsQuery =
        "state isDraft headRefOid headRefName body additions deletions mergedAt "
        + "labels(first: 50) { nodes { name } } "
        + "comments(last: 100) { nodes { id author { login } authorAssociation body createdAt url } } "
        + "reviews(last: 50) { nodes { id author { login } authorAssociation body state submittedAt } } "
        + "commits(last: 1) { nodes { commit { statusCheckRollup { contexts(first: 100) { nodes { __typename "
        + "... on CheckRun { name conclusion status startedAt completedAt detailsUrl title checkSuite { workflowRun "
        + "{ databaseId event file { path } workflow { name } } } } "
        + "... on StatusContext { context state targetUrl createdAt description } } } } } } }";

    /// <summary>
    /// <c>check_from_graphql</c>: a check node with its nested workflow run flattened into <c>runId</c>, <c>event</c>,
    /// <c>workflowFile</c>, <c>workflowName</c>. A node without a run comes back as it is.
    /// </summary>
    public static JsonObject CheckFromGraphql(JsonObject x)
    {
        var run = Obj(Obj(x["checkSuite"])?["workflowRun"]);
        if (run is null)
        {
            return x;
        }

        var output = new JsonObject();
        foreach (var (key, value) in x)
        {
            if (key != "checkSuite")
            {
                output[key] = value?.DeepClone();
            }
        }

        output["runId"] = run["databaseId"]?.DeepClone();
        output["event"] = run["event"]?.DeepClone();
        output["workflowFile"] = Obj(run["file"])?["path"]?.DeepClone();
        output["workflowName"] = Obj(run["workflow"])?["name"]?.DeepClone();
        return output;
    }

    /// <summary><c>pr_from_graphql</c>: a <c>pullRequest</c> node → the fields that <c>gh pr view --json</c> gives.</summary>
    public static JsonObject PrFromGraphql(JsonObject node)
    {
        var commits = Obj(node["commits"])?["nodes"] is JsonArray { Count: > 0 } c ? c : new JsonArray(new JsonObject());
        var rollup = Obj(Obj(Obj(commits[^1])?["commit"])?["statusCheckRollup"]);
        return new JsonObject
        {
            ["state"] = node["state"]?.DeepClone(),
            ["isDraft"] = JsonRead.Truthy(node["isDraft"]),
            ["headRefOid"] = node["headRefOid"]?.DeepClone(),
            ["headRefName"] = node["headRefName"]?.DeepClone(),
            ["body"] = JsonRead.Or(node["body"], string.Empty)?.DeepClone(),
            ["additions"] = node["additions"]?.DeepClone(),
            ["deletions"] = node["deletions"]?.DeepClone(),
            ["mergedAt"] = node["mergedAt"]?.DeepClone(),
            ["labels"] = Truthy(Obj(node["labels"])?["nodes"]),
            ["comments"] = Truthy(Obj(node["comments"])?["nodes"]),
            ["reviews"] = Truthy(Obj(node["reviews"])?["nodes"]),
            ["statusCheckRollup"] = new JsonArray([.. Items(Obj(rollup?["contexts"])?["nodes"])
                .Where(JsonRead.Truthy)
                .Select(x => x is JsonObject o ? CheckFromGraphql(o).DeepClone() : x!.DeepClone())]),
        };
    }

    // (x or {}): a falsy value is an empty object; null stands for it here
    private static JsonObject? Obj(JsonNode? node) => node is JsonObject { Count: > 0 } o ? o : null;

    private static IEnumerable<JsonNode?> Items(JsonNode? node) => node is JsonArray a ? a : [];

    private static JsonArray Truthy(JsonNode? nodes) => new([.. Items(nodes).Where(JsonRead.Truthy).Select(x => x!.DeepClone())]);
}
