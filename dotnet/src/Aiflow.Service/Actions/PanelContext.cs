using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;
using Aiflow.Service.Desktop;

namespace Aiflow.Service.Actions;

/// <summary>
/// What the panel actions work with: the projects, the seams of the service, the way a project is hurried, the model
/// lists, the tabs and the opener.
/// </summary>
public sealed class PanelContext
{
    private readonly ConcurrentDictionary<string, OpencodeModels> _models = new(StringComparer.Ordinal);

    /// <param name="seams">The programs, the clock, the desktop.</param>
    /// <param name="projects">The projects of the panel.</param>
    /// <param name="host">The service of the panel; null: the one-project panel of <c>aiflow ui</c>.</param>
    /// <param name="wake">The wake of the one-project panel.</param>
    /// <param name="terminals">The terminals of the panel; null: sessions open only in an external terminal.</param>
    public PanelContext(ServiceSeams seams, LocalProjects projects, ServiceHost? host = null, Action? wake = null,
        ITerminalHost? terminals = null)
    {
        Seams = seams;
        Projects = projects;
        Host = host;
        WakeOne = wake;
        Terminals = terminals;
        Tabs = new SessionTabs(seams);
        Opener = new Opener(seams);
        ToolsDetector = new CliTools.CliDetector(seams);
    }

    /// <summary>The agent CLIs of the machine for the «Tools» card, with their cache.</summary>
    public CliTools.CliDetector ToolsDetector { get; }

    /// <summary>The terminals of the panel (<c>target: "panel"</c> of the session actions); null: none.</summary>
    public ITerminalHost? Terminals { get; }

    public ServiceSeams Seams { get; }

    public LocalProjects Projects { get; }

    /// <summary>The service of the panel; null: the one-project panel of <c>aiflow ui</c>.</summary>
    public ServiceHost? Host { get; }

    /// <summary>The panel of the service: it serves every registered project.</summary>
    public bool Service => Host is not null;

    public SessionTabs Tabs { get; }

    public Opener Opener { get; }

    public TimeProvider Clock => Seams.Clock;

    /// <summary>Sets the language of the interface: one for the whole service.</summary>
    public Action<string> SetLang { get; init; } = ServiceState.SetLang;

    /// <summary>The project leaves the registry of the service.</summary>
    public Action<string> Forget { get; init; } = root => new ServiceClient().Forget(root);

    /// <summary>
    /// The project joins the registry of the service (false: it was there). Null: the panel cannot add projects (the
    /// one-project panel of <c>aiflow ui</c>); the service panel sets it.
    /// </summary>
    public Func<string, bool>? Register { get; init; }

    /// <summary>The seams of the hosted sessions the session actions reach (the home folder, the holder channel); null: the real ones.</summary>
    public Aiflow.Tools.Sessions.HostedSeams? HostedSeams { get; init; }

    private Action? WakeOne { get; }

    /// <summary>A pass of the loop now.</summary>
    public void Wake()
    {
        if (Host is not null)
        {
            Host.Wake.Set();
        }
        else
        {
            WakeOne?.Invoke();
        }
    }

    /// <summary>
    /// The service panel passes this project at once, without waiting for the round over the others; the one-project
    /// panel wakes its loop.
    /// </summary>
    public void Hurry(Store store)
    {
        if (Host is not null)
        {
            Host.Hurry(store.Root);
        }
        else
        {
            WakeOne?.Invoke();
        }
    }

    /// <summary>The command into the queue, applied by a pass (see <see cref="ServiceSeams.QueueOrApply"/>).</summary>
    public void QueueOrApply(Store store, JsonObject cmd)
    {
        if (Seams.QueueOrApply is { } apply)
        {
            apply(store, cmd);
            return;
        }

        store.Command(cmd);
        Hurry(store);
    }

    /// <summary>The cached <c>opencode models</c> of the project.</summary>
    public OpencodeModels Models(Store store) => Models(store.Root);

    /// <summary>The cached <c>opencode models</c> run in <paramref name="root"/> (the home folder for the defaults of all projects).</summary>
    public OpencodeModels Models(string root) =>
        _models.GetOrAdd(PanelLinks.ProjectKey(root), _ => new OpencodeModels(root, Seams));
}
