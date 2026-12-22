using System.Text.Json.Nodes;

namespace Aiflow.Tools.Sessions;

/// <summary>
/// What a read-only reviewer session in a holder gets (<see cref="HolderCli.ReviewerLaunch"/>).
/// </summary>
/// <param name="Sid">The hosted session; its job folder takes the files of the reviewer.</param>
/// <param name="Name"><c>reviewer</c> (code) or <c>plan-reviewer</c>: the agent is <c>aiflow-&lt;name&gt;</c>.</param>
/// <param name="Instructions">The instructions of the reviewer (its system prompt).</param>
/// <param name="Folders">The attached folders it may read outside the working copy.</param>
/// <param name="Model">The model; empty: the CLI's default.</param>
/// <param name="Effort">The reasoning effort (the variant); empty: none.</param>
/// <param name="Env">
/// The environment of the reviewer's server over the holder's own (gh acts as the project's account): the keys that
/// differ, "" for a key it must not have.
/// </param>
/// <param name="Cwd">The working copy it reviews.</param>
/// <param name="UserEnv">
/// The user's whole environment: a CLI takes from it what its launch replaces (the user's own config file); null: none.
/// </param>
public sealed record ReviewerSpec(string Sid, string Name, string Instructions, IReadOnlyList<string> Folders, string Model,
    string Effort, IReadOnlyDictionary<string, string> Env, string Cwd, IReadOnlyDictionary<string, string>? UserEnv = null)
{
    /// <summary>The agent of the reviewer.</summary>
    public string Agent => "aiflow-" + Name;

    /// <summary><see cref="Env"/> as the <c>env</c> of a launch.</summary>
    public JsonObject EnvObject() => new(Env.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value)));
}
