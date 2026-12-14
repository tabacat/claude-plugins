namespace Aiflow.Queue.Dispatch;

/// <summary>
/// The parts of the Dispatcher that later tasks port. Each stub does what keeps the pass neutral: a check finds
/// nothing, a cleanup has nothing to do. The comment names the task that replaces it.
/// </summary>
public partial class Dispatcher
{
    // -- dotnet-dispatch-base: the base branch, its CI and the runners

    /// <summary><c>check_base</c> (→ dotnet-dispatch-base).</summary>
    internal void CheckBase()
    {
    }

    /// <summary><c>check_base_ci</c> (→ dotnet-dispatch-base).</summary>
    internal void CheckBaseCi()
    {
    }

    /// <summary><c>check_runners</c> (→ dotnet-dispatch-base).</summary>
    internal void CheckRunners()
    {
    }
}
