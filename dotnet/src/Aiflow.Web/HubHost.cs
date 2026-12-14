using Aiflow.Server.Modes;

namespace Aiflow.Server;

/// <summary>
/// The hub: <c>aiflow up --foreground --hub</c> (and the Docker image) runs it. The web server in
/// <see cref="AuthMode.Oidc"/> mode: the projects come from the snapshots of the nodes (<see cref="NodeProjects"/>),
/// the actions go to the nodes as commands (<see cref="NodeCommands"/>).
/// </summary>
public static class HubHost
{
    /// <summary>Builds and runs the hub until it stops. <paramref name="args"/> go to the ASP.NET Core host.</summary>
    public static void Run(string[] args)
    {
        var builder = WebHost.CreateBuilder(args);
        WebHost.Build(builder, AuthMode.Oidc(builder)).Run();
    }
}
