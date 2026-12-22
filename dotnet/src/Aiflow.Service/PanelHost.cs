using System.Net.Sockets;
using Aiflow.Core;
using Aiflow.Server;
using Aiflow.Server.Modes;
using Aiflow.Service.Actions;
using Aiflow.Service.Terminal;
using Aiflow.Tools;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Connections;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Aiflow.Service;

/// <summary>
/// The web server of the service in local mode on <c>127.0.0.1:&lt;ui_port&gt;</c> (<c>0</c>: off). A start that fails
/// (a busy or refused port, any other error) leaves the service without the panel, <see cref="Error"/> says why, and it
/// is tried again after 30 s. A changed <c>ui_port</c> of the service settings moves the panel to the new port without
/// a restart of the service.
/// </summary>
public sealed class PanelHost(ServiceHost host) : IDisposable
{
    private WebApplication? _app;
    private double _tried = double.NegativeInfinity;

    /// <summary>The port of the service settings (<c>ui_port</c> of <see cref="GlobalSettings"/>) the panel runs or will run on.</summary>
    public int Port { get; private set; } = GlobalSettings.Read().UiPort;

    /// <summary>Why the panel does not run, or empty.</summary>
    public string Error { get; private set; } = string.Empty;

    public bool Running => _app is not null;

    /// <summary>
    /// The web app of a panel: the projects of <paramref name="roots"/>, the actions (<see cref="PanelActions"/>), the
    /// session cache and the event sink of <paramref name="host"/> (null: the one-project panel of <c>aiflow ui</c>).
    /// <paramref name="sessions"/>: the session cache of a panel without the service (the service panel uses the cache of
    /// its host). <paramref name="seams"/>: the programs and the desktop of the actions (null: those of the host, else the
    /// real ones). One terminal host (<see cref="TerminalHost"/>) serves both the terminal routes and the actions that
    /// open sessions in the panel; the end of the app kills its programs. No request is logged: the address of a
    /// terminal WebSocket holds the panel token.
    /// </summary>
    public static WebApplication Build(string token, int port, bool service, Func<IEnumerable<string>> roots, TimeProvider clock,
        ServiceHost? host, Action? wake = null, ISessionCache? sessions = null, ServiceSeams? seams = null)
    {
        var builder = WebHost.CreateBuilder([]);
        builder.Logging.ClearProviders();
        var projects = new LocalProjects(roots, clock, sessions: sessions ?? host?.Sessions, cache: host?.StateCache,
            log: host is null ? null : host.LogLine);
        // the service writes the registry of its attach consoles: the queue tells by it a session watched in the panel
        var terminals = new TerminalHost(clock, log: host is null ? null : host.LogLine,
            registry: host is null ? null : PanelAttaches.DefaultPath());
        builder.Services.AddSingleton(clock);
        builder.Services.AddSingleton<IProjectSource>(projects);
        builder.Services.AddSingleton<IActionTarget>(ActionsOf(projects, host, wake, seams ?? host?.Seams ?? new ServiceSeams { Clock = clock }, terminals));
        builder.Services.AddSingleton<IPanelTools>(new PanelTools(clock));
        builder.Services.AddSingleton<IPanelNode>(new Node.PanelNode());
        builder.Services.AddSingleton<ITerminalHost>(terminals);
        builder.Services.AddSingleton<ISessionFeed>(new Sessions.SessionFeed());
        if (host is not null)
        {
            builder.Services.AddSingleton(host.Feed);
            builder.Services.AddSingleton<IEventSink>(host);
            builder.Services.AddSingleton<Server.Panel.IPanelLimits>(host.Limits);
        }

        var app = WebHost.Build(builder, AuthMode.Local(token, port, service));
        // an instance given to the container is not disposed by it
        app.Lifetime.ApplicationStopping.Register(terminals.Dispose);
        return app;
    }

    /// <summary>
    /// The actions of a panel: the handlers of <see cref="PanelActions"/> over <paramref name="projects"/>; the service
    /// panel hurries its projects, forgets them in its registry and is told which tasks the user took up.
    /// <paramref name="terminals"/>: the terminals of the panel (<c>target: "panel"</c>); null: sessions open only in an
    /// external terminal.
    /// </summary>
    public static LocalActions ActionsOf(LocalProjects projects, ServiceHost? host, Action? wake, ServiceSeams seams,
        ITerminalHost? terminals = null)
    {
        var context = host is null
            ? new PanelContext(seams, projects, wake: wake, terminals: terminals) { HostedSeams = seams.Hosted }
            : new PanelContext(seams, projects, host, terminals: terminals)
            {
                Forget = root => host.State.Client.Forget(root),
                Register = root => host.State.Client.Register(root),
                HostedSeams = seams.Hosted,
            };
        return new LocalActions(PanelActions.Handlers(context), projects, host is null ? null : host.Toasts.Handled);
    }

    /// <summary>
    /// A changed port of the service settings stops the panel on the old one and binds the new one at once (0: stays
    /// off); then starts the panel when it is off, the port is set and the last try was 30 s ago.
    /// </summary>
    public void Ensure()
    {
        var want = GlobalSettings.Read().UiPort;
        if (want != Port)
        {
            Dispose();
            Port = want;
            Error = string.Empty;
            _tried = double.NegativeInfinity;
        }

        var now = ToastQueue.Seconds(host.Seams.Clock);
        if (_app is not null || Port == 0 || now - _tried < ServiceHost.PanelRetrySeconds)
        {
            return;
        }

        _tried = now;
        WebApplication? app = null;
        try
        {
            app = Build(ServiceClient.PanelToken(), Port, service: true, () => host.State.Client.Projects(), host.Seams.Clock, host);
            host.Seams.StartPanel(app);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            // whatever it is, the queue passes go on without the panel
            DisposeApp(app, host.LogLine);
            var error = StartError(Port, e)
                + Lang.L($"; повтор через {ServiceHost.PanelRetrySeconds} с", $"; retry in {ServiceHost.PanelRetrySeconds} s");
            if (error != Error)
            {
                host.LogLine($"панель не запущена: {error}"); // once for each reason, not at each retry
            }

            Error = error;
            return;
        }

        _app = app;
        Error = string.Empty;
        new Thread(() => host.WarmDaily()) { IsBackground = true, Name = "aiflow-warm-daily" }.Start();
    }

    /// <summary>Stops the panel. A stop that fails is logged and the panel is forgotten: it never throws.</summary>
    public void Dispose()
    {
        if (_app is { } app)
        {
            _app = null;
            Stop(app, host.Seams.StopPanel, host.LogLine);
        }
    }

    /// <summary>
    /// Why the web server did not start on <paramref name="port"/>: the port is busy, the system does not allow it (a
    /// reserved range of Windows), or another failure with its own text.
    /// </summary>
    public static string StartError(int port, Exception e)
    {
        for (var cause = e; cause is not null; cause = cause.InnerException)
        {
            switch (cause)
            {
                case AddressInUseException or SocketException { SocketErrorCode: SocketError.AddressAlreadyInUse }:
                    return Lang.L($"порт {port} занят ({e.Message})", $"port {port} is busy ({e.Message})");
                case SocketException { SocketErrorCode: SocketError.AccessDenied }:
                    return Lang.L($"порт {port} не разрешён системой ({e.Message})",
                        $"port {port} is not allowed by the system ({e.Message})");
            }
        }

        return Lang.L($"панель на порту {port} не запустилась ({e.GetType().Name}: {e.Message})",
            $"the panel did not start on port {port} ({e.GetType().Name}: {e.Message})");
    }

    /// <summary>Stops and disposes the web server of a panel; a failure goes to <paramref name="log"/> and stops nothing.</summary>
    public static void Stop(WebApplication app, Action<WebApplication> stop, Action<string> log)
    {
        try
        {
            stop(app);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log(Lang.L($"панель остановлена с ошибкой: {e.Message}", $"the panel stopped with an error: {e.Message}"));
        }

        DisposeApp(app, log);
    }

    private static void DisposeApp(WebApplication? app, Action<string> log)
    {
        try
        {
            (app as IDisposable)?.Dispose();
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            log(Lang.L($"панель остановлена с ошибкой: {e.Message}", $"the panel stopped with an error: {e.Message}"));
        }
    }
}
