using System.Net;

namespace Aiflow.Server.Options;

public sealed record ProxyList(IReadOnlyList<IPAddress> Addresses, IReadOnlyList<IPNetwork> Networks)
{
    /// <summary>Parses a comma-separated list of IPs and CIDRs. Throws on an invalid entry.</summary>
    public static ProxyList Parse(string? value)
    {
        var addresses = new List<IPAddress>();
        var networks = new List<IPNetwork>();

        foreach (var raw in (value ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (raw.Contains('/'))
            {
                if (!IPNetwork.TryParse(raw, out var network))
                {
                    throw Invalid(raw);
                }

                networks.Add(network);
            }
            else
            {
                if (!IPAddress.TryParse(raw, out var address))
                {
                    throw Invalid(raw);
                }

                addresses.Add(address);
            }
        }

        return new ProxyList(addresses, networks);
    }

    private static InvalidOperationException Invalid(string entry) =>
        new($"Aiflow:KnownProxies entry '{entry}' is neither an IP address nor a CIDR network.");
}
