using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>The version of the app, its update and the plugins of the harnesses.</summary>
internal sealed class UpdateActions(PanelContext context)
{
    private readonly PanelContext _c = context;
    private readonly Lock _gate = new();
    private Task<string>? _update;
    private UpdateProgress? _progress;

    /// <summary>The app of this machine; only the local panel may update it.</summary>
    internal JsonObject Version(string origin)
    {
        var info = _c.Seams.VersionInfo();
        var panel = origin == LocalActions.Panel;
        var can = panel && JsonRead.Truthy(info["can_update"]);
        var reason = panel ? JsonRead.Str(JsonRead.Or(info["reason"], string.Empty))
            : L("обновление — только в локальной панели", "updating is only in the local panel");
        // the harnesses of this machine: only the local panel updates their plugins
        var harnesses = panel
            ? new JsonArray([.. new Harness.Harnesses(_c.Seams.PanelHarnessEnv).All.Select(h => (JsonNode)new JsonObject
            {
                ["name"] = h.Name,
                ["title"] = h.Title,
                ["installed"] = h.IsInstalled(),
                ["plugin"] = h.SupportsPluginUpdate,
            })])
            : [];
        return new JsonObject
        {
            ["build"] = info["build"]?.DeepClone(),
            ["release_url"] = info["release_url"]?.DeepClone(),
            ["channel"] = info["channel"]?.DeepClone(),
            ["can_update"] = can,
            ["reason"] = can ? string.Empty : reason,
            ["harnesses"] = harnesses,
            ["updating"] = panel ? Updating() : null,
        };
    }

    /// <summary>
    /// <c>update_plugin</c> <c>{harness}</c>: the plugin of one harness, as <c>aiflow plugin update --harness</c>; only
    /// the local panel. → <c>{output}</c>, or the error with the text the CLI prints.
    /// </summary>
    internal (int, JsonObject) UpdatePlugin(JsonObject body, string origin) =>
        PluginStep(body, origin, Harness.Harnesses.PluginUpdate, h => h.UpdatePlugin());

    /// <summary>
    /// <c>install_plugin</c> <c>{harness}</c>: installs the plugin of one harness, as <c>aiflow plugin install --harness</c>;
    /// only the local panel. → <c>{output}</c>, or the error with the text the CLI prints.
    /// </summary>
    internal (int, JsonObject) InstallPlugin(JsonObject body, string origin) =>
        PluginStep(body, origin, Harness.Harnesses.PluginInstall, h => h.InstallPlugin());

    private (int, JsonObject) PluginStep(JsonObject body, string origin, string operation, Func<Harness.IHarness, Harness.HarnessStep> run)
    {
        if (origin != LocalActions.Panel)
        {
            return Error(403, L("обновление — только в локальной панели", "updating is only in the local panel"));
        }

        try
        {
            var name = JsonRead.Truthy(body["harness"]) ? JsonRead.Str(body["harness"]) : string.Empty;
            var harness = new Harness.Harnesses(_c.Seams.PanelHarnessEnv).Resolve(name.Length > 0 ? [name] : [], operation)[0];
            var step = run(harness);
            return step.Ok ? Ok(new JsonObject { ["output"] = step.Text() }) : Error(400, step.Text());
        }
        catch (AiflowError e)
        {
            return Error(400, e.Message);
        }
    }

    /// <summary><c>check_update</c>: whether GitHub has an app release newer than this one.</summary>
    internal (int, JsonObject) CheckUpdate()
    {
        try
        {
            return (200, _c.Seams.CheckUpdate());
        }
        catch (AiflowError e)
        {
            return Error(502, e.Message);
        }
    }

    /// <summary>
    /// <c>update_app</c>: installs the newest release (Windows; the app restarts) or gives the Linux command. The download
    /// goes on after the answer: <c>get_version</c> tells its progress. A second call joins the update that runs.
    /// </summary>
    internal (int, JsonObject) UpdateApp(string origin)
    {
        if (origin != LocalActions.Panel)
        {
            return Error(403, L("обновление — только в локальной панели", "updating is only in the local panel"));
        }

        Task<string> update;
        lock (_gate)
        {
            if (_update is not { IsCompleted: false })
            {
                _progress = null;
                var found = new TaskCompletionSource();
                _update = Task.Run(() => _c.Seams.ApplyUpdate(p =>
                {
                    _progress = p;
                    found.TrySetResult();
                }));
                Task.WaitAny(_update, found.Task);
            }

            update = _update;
        }

        if (!update.IsCompleted)
        {
            return Ok(new JsonObject { ["updating"] = Updating() });
        }

        try
        {
            return Ok(new JsonObject { ["output"] = update.GetAwaiter().GetResult() });
        }
        catch (AiflowError e)
        {
            _progress = null; // this answer tells the error
            return Error(400, e.Message);
        }
    }

    /// <summary>The update that runs or has failed: <c>{version, percent, size, preparing, installing, error}</c>; null without one.</summary>
    private JsonObject? Updating() => _progress is not { } p ? null : new JsonObject
    {
        ["version"] = p.Version,
        ["percent"] = p.Percent,
        ["size"] = p.Size,
        ["preparing"] = p.Preparing,
        ["installing"] = p.Installing,
        ["error"] = _update is { IsFaulted: true } failed ? failed.Exception!.GetBaseException().Message : null,
    };
}
