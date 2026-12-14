using System.Text.Json.Nodes;

namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The members that <see cref="ProcessCommands"/> calls and that later tasks port. Each stub keeps the command
/// neutral: it is consumed, and nothing changes. The comment names the task that replaces it.
/// </summary>
public partial class Dispatcher
{
    // -- dotnet-dispatch-flow: the red base branch

    /// <summary><c>accept_red</c> (→ dotnet-dispatch-flow): the user lets the queue go on with a red base branch.</summary>
    internal void AcceptRed()
    {
    }

    /// <summary><c>want_base_fix</c> (→ dotnet-dispatch-flow): the user asks for a task that repairs the base branch.</summary>
    internal void WantBaseFix()
    {
    }

    // -- dotnet-dispatch-plan: amendments

    /// <summary>
    /// <c>add_amendment</c> (→ dotnet-dispatch-plan): the amendment item added to the task; here none, and the
    /// <c>amend</c> command is consumed without effect.
    /// </summary>
    internal JsonObject? AddAmendment(JsonObject t, string text, string source, string? author = null) => null;

    /// <summary><c>post_amendment</c> (→ dotnet-dispatch-plan): the amendment as a PR comment.</summary>
    internal void PostAmendment(JsonObject t, JsonObject item)
    {
    }
}
