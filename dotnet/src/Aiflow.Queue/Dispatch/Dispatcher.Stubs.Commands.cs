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
}
