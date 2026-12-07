using System.Net;
using System.Text.Json;
using Aiflow.Server.Nodes;

namespace Aiflow.Server.Tests.Nodes;

public sealed class ProtocolTests
{
    private static List<string> ExampleFiles() =>
        [.. Directory.GetFiles(ProtocolSchemas.ExamplesDir, "*.json").Select(f => Path.GetFileName(f)).Order()];

    public static TheoryData<string> Examples() => [.. ExampleFiles()];

    private static string SchemaOf(string exampleFile) => exampleFile[..exampleFile.IndexOf(".example", StringComparison.Ordinal)];

    [Theory]
    [InlineData(null)]
    [InlineData("2")]
    [InlineData("0")]
    [InlineData("one")]
    public async Task Missing_or_unknown_protocol_version_gets_426(string? version)
    {
        using var host = new NodeTestHost();
        foreach (var path in new[] { "/challenge", "/token", "/ping" })
        {
            var request = new HttpRequestMessage(path == "/ping" ? HttpMethod.Get : HttpMethod.Post, NodeProtocol.PathPrefix + path)
            {
                Content = path == "/ping" ? null : new StringContent("{}", System.Text.Encoding.UTF8, "application/json"),
            };
            request.Headers.Remove(NodeProtocol.VersionHeader);
            if (version is not null)
            {
                request.Headers.Add(NodeProtocol.VersionHeader, version);
            }

            using var client = host.App.CreateClient();
            var response = await client.SendAsync(request);
            var body = await response.Content.ReadAsStringAsync();

            Assert.Equal(HttpStatusCode.UpgradeRequired, response.StatusCode);
            ProtocolSchemas.AssertValid("unsupported-protocol.426", body);
            Assert.Equal([1], JsonDocument.Parse(body).RootElement.GetProperty("supported").EnumerateArray().Select(x => x.GetInt32()));
        }
    }

    [Fact]
    public async Task Healthz_does_not_need_the_protocol_header()
    {
        using var host = new NodeTestHost();
        using var client = host.App.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/healthz")).StatusCode);
    }

    [Fact]
    public void Every_schema_has_an_example()
    {
        var withExamples = ExampleFiles().Select(SchemaOf).ToHashSet();
        foreach (var schema in Directory.GetFiles(ProtocolSchemas.Dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)))
        {
            Assert.Contains(schema, withExamples);
        }
    }

    [Theory]
    [MemberData(nameof(Examples))]
    public void Every_example_validates_against_its_schema(string exampleFile)
    {
        ProtocolSchemas.AssertValid(SchemaOf(exampleFile), File.ReadAllText(Path.Combine(ProtocolSchemas.ExamplesDir, exampleFile)));
    }

    [Fact]
    public void Request_examples_pass_the_server_validation()
    {
        var challenge = Read<NodeDtos.ChallengeRequest>("challenge.request.example.json");
        Assert.Null(challenge.Validate());

        var token = Read<NodeDtos.TokenRequest>("token.request.example.json");
        Assert.Null(token.Validate());

        var enroll = Read<NodeDtos.EnrollRequest>("enroll.request.example.json");
        Assert.Null(enroll.Validate());
        Assert.True(NodeKey.TryParsePublicKey(enroll.PublicKey, out var key, out var nodeId));
        key.Dispose();
        Assert.Equal(token.NodeId, nodeId);
    }

    [Fact]
    public void Server_response_bodies_serialize_to_the_schemas()
    {
        var now = new DateTimeOffset(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
        var secret = NodeKey.NewSecret();

        AssertSerializedValid("challenge.response", new NodeDtos.ChallengeResponse(secret, NodeProtocol.FormatTime(now)));
        AssertSerializedValid("token.response", new NodeDtos.TokenResponse(secret, NodeProtocol.FormatTime(now)));
        AssertSerializedValid("enroll.response", new NodeDtos.EnrollResponse(secret, "pending"));
        AssertSerializedValid("node-status.403", new NodeProtocol.StatusBody("revoked"));
        AssertSerializedValid("node-status.409", new NodeProtocol.StatusBody("approved"));
        AssertSerializedValid("error", new NodeProtocol.ErrorBody("rate_limited", "x"));
        AssertSerializedValid("unsupported-protocol.426", new NodeProtocol.UnsupportedBody("unsupported_protocol", "x", NodeProtocol.Supported));
    }

    [Fact]
    public void Validator_reports_violations()
    {
        var schema = ProtocolSchemas.Load("token.response");
        Assert.NotEmpty(ProtocolSchemas.Validate(schema, Parse("{\"token\":\"short\",\"expires_at\":\"2026-12-07T12:00:00Z\"}")));
        Assert.NotEmpty(ProtocolSchemas.Validate(schema, Parse($"{{\"token\":\"{NodeKey.NewSecret()}\"}}")));
        Assert.NotEmpty(ProtocolSchemas.Validate(schema, Parse($"{{\"token\":\"{NodeKey.NewSecret()}\",\"expires_at\":\"2026-12-07T12:00:00+01:00\"}}")));
        Assert.NotEmpty(ProtocolSchemas.Validate(schema, Parse($"{{\"token\":\"{NodeKey.NewSecret()}\",\"expires_at\":\"2026-12-07T12:00:00Z\",\"x\":1}}")));
        Assert.NotEmpty(ProtocolSchemas.Validate(ProtocolSchemas.Load("unsupported-protocol.426"), Parse("{\"error\":\"unsupported_protocol\",\"supported\":[2]}")));
        Assert.NotEmpty(ProtocolSchemas.Validate(ProtocolSchemas.Load("error"), Parse("{\"error\":\"busy\",\"message\":\"x\"}")));
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    private static T Read<T>(string example) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(ProtocolSchemas.ExamplesDir, example)), NodeProtocol.Json)!;

    private static void AssertSerializedValid<T>(string schema, T value) =>
        ProtocolSchemas.AssertValid(schema, JsonSerializer.Serialize(value, NodeProtocol.Json));
}
