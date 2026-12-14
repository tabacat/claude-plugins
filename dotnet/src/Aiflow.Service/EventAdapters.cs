using System.Text.Json.Nodes;

namespace Aiflow.Service;

/// <summary>
/// An adapter of an event source (<c>aiflow_events.adapters()</c>): it turns what its source sends into events of
/// <see cref="Aiflow.Core.Events"/>. Two ways in: <see cref="Run"/>, which the service keeps in its own thread (a
/// subscription to the source), and <see cref="Webhook"/>, a request of the source to <c>POST /api/notify?source=…</c>.
/// </summary>
public interface IEventAdapter
{
    /// <summary>
    /// <c>run(cfg, roots, submit, log)</c>: follows the source until <paramref name="stop"/>; each event goes to
    /// <paramref name="submit"/> (the service's <c>Events.Submit</c>). <paramref name="roots"/> gives the projects of the
    /// service, <paramref name="cfg"/> is the source's entry of the settings.
    /// </summary>
    void Run(JsonObject cfg, Func<IReadOnlyList<string>> roots, Func<JsonObject, JsonObject> submit, Action<string> log,
        CancellationToken stop);

    /// <summary><c>webhook(body, query, roots)</c>: the events of one request of the source (none, one or several).</summary>
    List<JsonObject> Webhook(JsonObject body, IReadOnlyDictionary<string, string>? query = null,
        Func<IReadOnlyList<string>>? roots = null);
}

/// <summary><c>aiflow_events.adapters()</c>: the adapters of the event sources by their type.</summary>
public static class EventAdapters
{
    /// <summary>type → adapter.</summary>
    public static IReadOnlyDictionary<string, IEventAdapter> All { get; } = new Dictionary<string, IEventAdapter>(StringComparer.Ordinal)
    {
        [Agentation.Source] = new AgentationAdapter(),
    };

    /// <summary>The adapter of the type, or null: <c>adapters().get(type)</c>.</summary>
    public static IEventAdapter? Of(string type) => All.TryGetValue(type, out var a) ? a : null;
}

/// <summary>The agentation source as an <see cref="IEventAdapter"/>: <see cref="Agentation.Run"/> and <see cref="Agentation.Webhook"/>.</summary>
public sealed class AgentationAdapter : IEventAdapter
{
    /// <inheritdoc/>
    public void Run(JsonObject cfg, Func<IReadOnlyList<string>> roots, Func<JsonObject, JsonObject> submit, Action<string> log,
        CancellationToken stop) => Agentation.Run(cfg, roots, submit, log, stop);

    /// <inheritdoc/>
    public List<JsonObject> Webhook(JsonObject body, IReadOnlyDictionary<string, string>? query = null,
        Func<IReadOnlyList<string>>? roots = null) => Agentation.Webhook(body, query, roots);
}
