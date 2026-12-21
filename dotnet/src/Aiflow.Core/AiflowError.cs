using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>An error the engine shows to a person as is (<c>AiflowError</c>): its message is the whole text.</summary>
public class AiflowError : Exception
{
    public AiflowError()
    {
    }

    public AiflowError(string message)
        : base(message)
    {
    }

    public AiflowError(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>A pass over the project already runs in another process (<c>TickBusy</c>).</summary>
public class TickBusy : AiflowError
{
    public TickBusy()
    {
    }

    public TickBusy(string message)
        : base(message)
    {
    }

    public TickBusy(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The pass lock of the project was not free within the wait (<c>aiflow cancel</c>, the panel's cancel): the panel
/// puts the action into the queue instead.
/// </summary>
public class QueueBusyError : AiflowError
{
    public QueueBusyError()
    {
    }

    public QueueBusyError(string message)
        : base(message)
    {
    }

    public QueueBusyError(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>
/// The queue pass reached its end, but some tasks failed with an error in the aiflow code (<c>TaskErrors</c>). The
/// pass handled the other tasks and saved the state. <see cref="Events"/> are the events of this pass: show them as
/// usual.
/// </summary>
public class TaskErrors : AiflowError
{
    public TaskErrors()
    {
    }

    public TaskErrors(string message)
        : base(message)
    {
    }

    public TaskErrors(string message, Exception inner)
        : base(message, inner)
    {
    }

    public TaskErrors(string message, IReadOnlyList<JsonObject> events)
        : base(message)
    {
        Events = events;
    }

    public IReadOnlyList<JsonObject> Events { get; } = [];
}
