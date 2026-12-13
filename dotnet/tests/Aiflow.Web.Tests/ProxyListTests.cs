using System.Net;
using Aiflow.Server.Options;

namespace Aiflow.Server.Tests;

public class ProxyListTests
{
    [Fact]
    public void Empty_value_gives_empty_lists()
    {
        var list = ProxyList.Parse(null);

        Assert.Empty(list.Addresses);
        Assert.Empty(list.Networks);
    }

    [Fact]
    public void Parses_ip()
    {
        var list = ProxyList.Parse("10.0.0.5");

        Assert.Equal([IPAddress.Parse("10.0.0.5")], list.Addresses);
        Assert.Empty(list.Networks);
    }

    [Fact]
    public void Parses_cidr()
    {
        var list = ProxyList.Parse("172.16.0.0/12");

        Assert.Empty(list.Addresses);
        Assert.Single(list.Networks);
        Assert.Equal(IPNetwork.Parse("172.16.0.0/12"), list.Networks[0]);
    }

    [Fact]
    public void Parses_mixed_list_with_spaces()
    {
        var list = ProxyList.Parse("10.0.0.5, 192.168.0.0/16 ,::1");

        Assert.Equal(2, list.Addresses.Count);
        Assert.Single(list.Networks);
    }

    [Theory]
    [InlineData("not-an-ip")]
    [InlineData("10.0.0.5,bogus")]
    [InlineData("10.0.0.0/99")]
    public void Invalid_entry_throws(string value)
    {
        var ex = Assert.Throws<InvalidOperationException>(() => ProxyList.Parse(value));

        Assert.Contains("KnownProxies", ex.Message);
    }
}
