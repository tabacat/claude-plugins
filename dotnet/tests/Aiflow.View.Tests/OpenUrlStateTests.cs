namespace Aiflow.View.Tests;

/// <summary>The <c>open_url</c> of a task card: <c>test_open_link.py</c> status tests.</summary>
public sealed class OpenUrlStateTests : ViewCase
{
    private sealed class Panel(string url, bool protocol) : IPanelLinks
    {
        public string PanelUrl() => url;

        public bool ProtocolRegistered() => protocol;
    }

    private object? OpenUrl(IPanelLinks links)
    {
        Add("t1");
        var state = ViewState.BuildState(Store, clock: Clock, links: links, version: "test");
        return (string?)((System.Text.Json.Nodes.JsonArray)state["tasks"]!)[0]!["open_url"];
    }

    [Fact]
    public void Task_has_a_browser_link_with_a_port_and_no_link_without_one()
    {
        var url = (string?)OpenUrl(new Panel("http://127.0.0.1:8765/", false));

        Assert.StartsWith("http://127.0.0.1:8765/#open=t1&project=", url, StringComparison.Ordinal);
        Assert.Null(OpenUrl(new Panel(string.Empty, false)));
    }

    [Fact]
    public void Registered_protocol_still_gives_a_browser_link()
    {
        // a chat makes only http(s) links clickable
        var url = (string?)OpenUrl(new Panel("http://127.0.0.1:8765/", true));

        Assert.StartsWith("http://127.0.0.1:8765/#open=t1&project=", url, StringComparison.Ordinal);
    }

    [Fact]
    public void Link_is_the_one_the_helper_builds()
    {
        var url = (string?)OpenUrl(new Panel("http://127.0.0.1:8765/", false))!;
        var key = url[(url.IndexOf("project=", StringComparison.Ordinal) + "project=".Length)..];

        Assert.Equal(PanelLinks.TaskOpenUrl(Uri.UnescapeDataString(key), "t1", "http://127.0.0.1:8765/", app: false), url);
    }
}
