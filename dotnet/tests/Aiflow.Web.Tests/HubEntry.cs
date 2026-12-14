namespace Aiflow.Server.Tests;

/// <summary>
/// The entry point of the test assembly. <see cref="Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory{TEntryPoint}"/>
/// runs it and takes over the host it builds: the hub, started as <c>aiflow up --hub</c> starts it.
/// </summary>
public sealed class HubEntry
{
    private HubEntry()
    {
    }

    public static void Main(string[] args) => HubHost.Run(args);
}
