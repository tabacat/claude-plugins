using System.Text.Json;

namespace Aiflow.Server.Modes;

/// <summary>
/// Who runs the actions of the panel: the nodes through commands (hub) or the handlers of this machine (local).
/// One per mode.
/// </summary>
public interface IActionTarget
{
    /// <summary><c>POST /api/action</c> with the parsed body (any JSON value).</summary>
    Task<IResult> RunAsync(HttpContext context, JsonElement body, CancellationToken ct);

    /// <summary><c>GET /api/settings?project=…&amp;refresh=1</c>.</summary>
    Task<IResult> SettingsAsync(HttpContext context, string? project, bool refresh, CancellationToken ct);
}
