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

    [Fact]
    public void Schema_files_are_exactly_the_protocol_ones()
    {
        Assert.Equal(
            [
                "challenge.request.json", "challenge.response.json", "command-result.request.json", "commands.response.json",
                "enroll.request.json", "enroll.response.json", "error.json", "node-status.403.json", "node-status.409.json",
                "state.request.json", "token.request.json", "token.response.json", "unsupported-protocol.426.json",
            ],
            Directory.GetFiles(ProtocolSchemas.Dir, "*.json").Select(f => Path.GetFileName(f)).Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Schemas_have_headers_closed_objects_and_only_the_allowed_keywords()
    {
        foreach (var file in Directory.GetFiles(ProtocolSchemas.Dir, "*.json"))
        {
            var name = Path.GetFileName(file);
            var schema = ProtocolSchemas.Load(Path.GetFileNameWithoutExtension(file));

            Assert.Equal("https://json-schema.org/draft/2020-12/schema", schema.GetProperty("$schema").GetString());
            Assert.False(string.IsNullOrEmpty(schema.GetProperty("title").GetString()), name);
            Assert.False(string.IsNullOrEmpty(schema.GetProperty("description").GetString()), name);
            Assert.Equal(JsonValueKind.False, schema.GetProperty("additionalProperties").ValueKind);
            Assert.Equal([], UnknownKeywords(schema, name));
        }
    }

    [Fact]
    public void Every_example_belongs_to_a_schema()
    {
        var stems = Directory.GetFiles(ProtocolSchemas.Dir, "*.json").Select(f => Path.GetFileNameWithoutExtension(f)).ToList();
        foreach (var example in ExampleFiles())
        {
            Assert.True(stems.Any(s => example.StartsWith(s + ".example", StringComparison.Ordinal)), example);
        }
    }

    [Fact]
    public void Schemas_refuse_the_bad_bodies()
    {
        var enroll = ProtocolSchemas.Load("enroll.request");
        var good = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(ProtocolSchemas.ExamplesDir, "enroll.request.example.json")))!.AsObject();
        JsonElement With(string key, System.Text.Json.Nodes.JsonNode value)
        {
            var copy = good.DeepClone().AsObject();
            copy[key] = value;
            return Parse(copy.ToJsonString());
        }

        Assert.Empty(ProtocolSchemas.Validate(enroll, Parse(good.ToJsonString())));
        Assert.NotEmpty(ProtocolSchemas.Validate(enroll, With("surprise", 1)));
        Assert.NotEmpty(ProtocolSchemas.Validate(enroll, With("name", new string('x', 65))));
        Assert.NotEmpty(ProtocolSchemas.Validate(enroll, With("name", string.Empty)));
        Assert.NotEmpty(ProtocolSchemas.Validate(enroll, With("challenge", "short")));
        Assert.NotEmpty(ProtocolSchemas.Validate(ProtocolSchemas.Load("error"), Parse("""{"error": "made_up", "message": "x"}""")));
        var challenge = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(ProtocolSchemas.ExamplesDir, "challenge.response.example.json")))!.AsObject();
        challenge["expires_at"] = "2026-12-07T10:00:00+03:00";
        Assert.NotEmpty(ProtocolSchemas.Validate(ProtocolSchemas.Load("challenge.response"), Parse(challenge.ToJsonString())));
        var unsupported = ProtocolSchemas.Load("unsupported-protocol.426");
        Assert.NotEmpty(ProtocolSchemas.Validate(unsupported, Parse("""{"error": "unsupported_protocol", "supported": [2]}""")));
        Assert.NotEmpty(ProtocolSchemas.Validate(unsupported, Parse("""{"error": "unsupported_protocol", "supported": []}""")));
        Assert.NotEmpty(ProtocolSchemas.Validate(ProtocolSchemas.Load("node-status.403"), Parse("""{"status": "approved"}""")));
    }

    private static readonly HashSet<string> Allowed =
    [
        "type", "properties", "required", "additionalProperties", "const", "enum", "pattern", "minLength", "maxLength", "format",
        "items", "minItems", "contains", "title", "description", "$schema", "$id",
    ];

    private static List<string> UnknownKeywords(JsonElement schema, string where)
    {
        var bad = new List<string>();
        foreach (var keyword in schema.EnumerateObject())
        {
            if (!Allowed.Contains(keyword.Name))
            {
                bad.Add($"{where}: {keyword.Name}");
            }

            if (keyword.Name == "properties")
            {
                foreach (var property in keyword.Value.EnumerateObject())
                {
                    bad.AddRange(UnknownKeywords(property.Value, $"{where}.{property.Name}"));
                }
            }
            else if (keyword.Name is "items" or "contains")
            {
                bad.AddRange(UnknownKeywords(keyword.Value, $"{where}.{keyword.Name}"));
            }
        }

        return bad;
    }

    private static JsonElement Parse(string json) => JsonDocument.Parse(json).RootElement;

    private static T Read<T>(string example) =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(Path.Combine(ProtocolSchemas.ExamplesDir, example)), NodeProtocol.Json)!;

    private static void AssertSerializedValid<T>(string schema, T value) =>
        ProtocolSchemas.AssertValid(schema, JsonSerializer.Serialize(value, NodeProtocol.Json));
}
