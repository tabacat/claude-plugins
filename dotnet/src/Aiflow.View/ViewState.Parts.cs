using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.View;

/// <summary>The parts of a task row of the panel state that have their own classes: <see cref="BoardSessions"/> and <see cref="QueueHolds"/>.</summary>
public static partial class ViewState
{
    /// <inheritdoc cref="BoardSessions.WhyByState"/>
    public static IReadOnlyDictionary<string, string> WhyByState => BoardSessions.WhyByState;

    /// <inheritdoc cref="BoardSessions.ReviewerSession"/>
    public static JsonObject? ReviewerSession(Store store, string tid) => BoardSessions.ReviewerSession(store, tid);

    /// <inheritdoc cref="BoardSessions.WakeReasons"/>
    public static Dictionary<string, string> WakeReasons() => BoardSessions.WakeReasons();

    /// <inheritdoc cref="BoardSessions.SessionPurpose"/>
    public static string? SessionPurpose(JsonObject t, int n, JsonObject e) => BoardSessions.SessionPurpose(t, n, e);

    /// <inheritdoc cref="BoardSessions.SessionSteps"/>
    public static JsonObject SessionSteps(Store store, JsonObject t, JsonObject? sessions, Func<string, JsonNode?>? reviews = null) =>
        BoardSessions.SessionSteps(store, t, sessions, reviews);

    /// <inheritdoc cref="BoardSessions.SessionNow"/>
    public static JsonObject? SessionNow(Store store, JsonObject t, JsonObject cur, JsonObject? sessions) =>
        BoardSessions.SessionNow(store, t, cur, sessions);

    /// <inheritdoc cref="BoardSessions.ReviewerSessions"/>
    public static List<JsonObject> ReviewerSessions(Store store, string tid) => BoardSessions.ReviewerSessions(store, tid);

    /// <inheritdoc cref="QueueHolds.BaseFixNote"/>
    public static string BaseFixNote(JsonObject q, JsonObject? cfg, IReadOnlyDictionary<string, JsonObject>? byId, TimeProvider? clock = null) =>
        QueueHolds.BaseFixNote(q, cfg, byId, clock);

    /// <inheritdoc cref="QueueHolds.PausedState"/>
    public static JsonObject? PausedState(JsonObject q) => QueueHolds.PausedState(q);

    /// <inheritdoc cref="QueueHolds.ReviewHoldState"/>
    public static JsonObject? ReviewHoldState(JsonObject q, JsonObject? cfg = null, IReadOnlyDictionary<string, JsonObject>? byId = null,
        TimeProvider? clock = null) => QueueHolds.ReviewHoldState(q, cfg, byId, clock);

    /// <inheritdoc cref="QueueHolds.HoldText"/>
    public static string HoldText(JsonObject t) => QueueHolds.HoldText(t);
}
