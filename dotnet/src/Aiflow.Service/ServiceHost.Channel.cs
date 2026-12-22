using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>The answers of the pipe of the service.</summary>
public sealed partial class ServiceHost
{
    /// <summary>
    /// The answer of the pipe (<see cref="ServiceChannel"/>): <c>ping</c> → this service; <c>show</c> → the window of the
    /// address (the panel without one) through <see cref="ServiceSeams.OpenWindow"/>; <c>panel_link</c> → the one-time
    /// sign-in link of the panel address (<see cref="ServiceState.SignInLink"/>), for the desktop shell; <c>stop</c> → the
    /// normal end.
    /// </summary>
    public JsonObject Answer(JsonObject request)
    {
        var cmd = JsonRead.AsString(request["cmd"]);
        switch (cmd)
        {
            case "ping":
                return new JsonObject
                {
                    ["ok"] = true,
                    ["pid"] = Environment.ProcessId,
                    // version: numeric (the protocol and old clients parse it); build: the full version to compare
                    ["version"] = BuildInfo.Numeric(Seams.OwnVersion),
                    ["build"] = Seams.OwnVersion,
                    ["session"] = ServiceInstance.Session(),
                    ["url"] = ServiceState.PanelUrl(ServiceState.Info()),
                };
            case "show":
                var url = JsonRead.AsString(request["url"]) is { Length: > 0 } given ? given : ServiceState.PanelUrl(ServiceState.Info());
                if (url.Length == 0)
                {
                    return ServiceChannel.Error("the panel is turned off");
                }

                if (!Uri.TryCreate(url, UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
                {
                    return ServiceChannel.Error("not an http address: " + url);
                }

                return Show(url);
            case "panel_link":
                var page = JsonRead.AsString(request["url"]) is { Length: > 0 } asked ? asked : ServiceState.PanelUrl(ServiceState.Info());
                return page.Length == 0
                    ? ServiceChannel.Error("the panel is turned off")
                    : new JsonObject { ["ok"] = true, ["url"] = ServiceState.SignInLink(page) };
            case "hurry":
                // a local event (a session turn, a review, a queue command): pass that project at once. An unknown
                // root is not hurried; the reply says so.
                var hurryRoot = JsonRead.AsString(request["root"]) ?? string.Empty;
                if (hurryRoot.Length == 0)
                {
                    return ServiceChannel.Error("hurry needs a root");
                }

                var hurryKey = PanelLinks.ProjectKey(hurryRoot);
                var known = Client.Projects().Any(r => PanelLinks.ProjectKey(r) == hurryKey);
                if (known)
                {
                    Hurry(hurryRoot);
                }

                return new JsonObject { ["ok"] = true, ["hurried"] = known };
            case "stop":
                LogLine("служба aiflow: команда stop");
                RequestStop();
                return new JsonObject { ["ok"] = true };
            default:
                return ServiceChannel.Error($"unknown command: {cmd ?? "(none)"}");
        }
    }

    /// <summary>How long the reply to <c>show</c> waits for the window: its start through WMI may take seconds, and the client exits at once.</summary>
    public static readonly TimeSpan ShowWait = TimeSpan.FromSeconds(1.5);

    // show: the window opens beside the channel; the reply says how when it opened in time, else that it is opening
    private JsonObject Show(string url)
    {
        var open = Task.Run(() => Seams.OpenWindow(url));
        try
        {
            if (open.Wait(ShowWait))
            {
                return new JsonObject { ["ok"] = true, ["how"] = open.Result };
            }
        }
        catch (AggregateException e)
        {
            return ServiceChannel.Error((e.InnerException ?? e).Message);
        }

        _ = open.ContinueWith(
            t => LogLine($"окно панели не открылось: {(t.Exception?.InnerException ?? t.Exception)?.Message}"),
            CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        return new JsonObject { ["ok"] = true, ["how"] = Lang.L("окно открывается", "the window is opening") };
    }
}
