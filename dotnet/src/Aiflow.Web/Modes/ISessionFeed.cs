using System.Text.Json.Nodes;

namespace Aiflow.Server.Modes;

/// <summary>
/// The events of the sessions in a holder (<c>aiflow-events/1</c>) for the session routes of the local panel. The
/// service implements it over the event logs of the hosted sessions; a panel without it has no session routes.
/// </summary>
public interface ISessionFeed
{
    /// <summary>
    /// The events of <paramref name="sid"/> with a <c>seq</c> above <paramref name="after"/>, in order; null: there is
    /// no such session.
    /// </summary>
    IReadOnlyList<JsonObject>? Events(string sid, long after);

    /// <summary>
    /// The new events of <paramref name="sid"/> step by step, from the one after <paramref name="after"/>; null: there is
    /// no such session.
    /// </summary>
    ISessionTail? Tail(string sid, long after);

    /// <summary>The record of <paramref name="sid"/> as the panel shows it (status, waiting_for, ...); null: no such session.</summary>
    JsonObject? Status(string sid);
}

/// <summary>A place in the events of one session. Not for several threads at once.</summary>
public interface ISessionTail
{
    /// <summary>The events that came since the last call, in order; empty: nothing new.</summary>
    IReadOnlyList<JsonObject> Next();
}
