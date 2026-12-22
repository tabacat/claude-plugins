using System.Text;
using System.Text.Json.Nodes;

namespace Aiflow.Core.Tests;

/// <summary>JSON exactly as Python's <c>json.dumps</c> writes it; the expected strings are Python's output.</summary>
public sealed class AiflowJsonTests : IDisposable
{
    // U+2028 is a line break for the C# compiler: the sample and the expected text name it by a placeholder.
    private static readonly string LineSeparator = ((char)0x2028).ToString();

    private static readonly string Sample = """
        {"s": "Привет \"q\" \\ \n\r\t\b\f \u0001 \u001f \u007f é 😀 <LS>", "n": [0, -5, 1.0, 1.5, 1e16, 1e15, 1e-5, 0.0001, -0.0, 123456789012345678901234567890, 2.5e-7, 1.7976931348623157e308], "b": [true, false, null], "e": {}, "l": [], "nested": {"x": {"y": [[], {}, [1, {"z": "w"}]]}}}
        """.Replace("<LS>", "\\u" + "2028", StringComparison.Ordinal);

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "aiflow-json-" + Guid.NewGuid().ToString("N"));

    public AiflowJsonTests() => Directory.CreateDirectory(_dir);

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void TextHasATwoSpaceIndentAndAFinalNewline()
    {
        // json.dumps(data, ensure_ascii=False, indent=2) + "\n"
        var expected = """
            {
              "s": "Привет \"q\" \\ \n\r\t\b\f \u0001 \u001f <DEL> é 😀 <LS>",
              "n": [
                0,
                -5,
                1.0,
                1.5,
                1e+16,
                1000000000000000.0,
                1e-05,
                0.0001,
                -0.0,
                123456789012345678901234567890,
                2.5e-07,
                1.7976931348623157e+308
              ],
              "b": [
                true,
                false,
                null
              ],
              "e": {},
              "l": [],
              "nested": {
                "x": {
                  "y": [
                    [],
                    {},
                    [
                      1,
                      {
                        "z": "w"
                      }
                    ]
                  ]
                }
              }
            }

            """.ReplaceLineEndings("\n").Replace("<DEL>", ((char)0x7f).ToString(), StringComparison.Ordinal)
            .Replace("<LS>", LineSeparator, StringComparison.Ordinal);

        Assert.Equal(expected, AiflowJson.Text(AiflowJson.Parse(Sample)));
    }

    [Fact]
    public void IndentedTakesAnyWidthAndAddsNoFinalNewline()
    {
        // json.dumps(data, ensure_ascii=False, indent=1): opencode.json of the reviewer; no final newline
        var data = AiflowJson.Parse("""
            {"agent": {"aiflow-reviewer": {"cost": 0.002, "tools": {}, "list": [], "deep": [1, {"a": null, "b": true}]}}, "имя": "ревьюер"}
            """);
        var expected = """
            {
             "agent": {
              "aiflow-reviewer": {
               "cost": 0.002,
               "tools": {},
               "list": [],
               "deep": [
                1,
                {
                 "a": null,
                 "b": true
                }
               ]
              }
             },
             "имя": "ревьюер"
            }
            """.ReplaceLineEndings("\n");
        Assert.Equal(expected, AiflowJson.Indented(data, 1));
        Assert.Equal(AiflowJson.Text(data), AiflowJson.Indented(data, 2) + "\n");
    }

    [Fact]
    public void LineKeepsNonAsciiAndDumpsEscapesIt()
    {
        Assert.Equal("{\"a\": [1, 2.5, \"я\"], \"b\": {}, \"c\": null}",
            AiflowJson.Line(AiflowJson.Parse("{\"a\":[1,2.5,\"я\"],\"b\":{},\"c\":null}")));

        var body = new JsonObject { ["pid"] = 1, ["at"] = "x", ["note"] = "Привет é 😀 " + (char)0x7f };
        var u = "\\" + "u"; // the escapes of json.dumps, built so that no editor turns them into the letters
        Assert.Equal(
            "{\"pid\": 1, \"at\": \"x\", \"note\": \""
            + $"{u}041f{u}0440{u}0438{u}0432{u}0435{u}0442 {u}00e9 {u}d83d{u}de00 {u}007f\"}}",
            AiflowJson.Dumps(body));
    }

    [Theory]
    [InlineData(0.1, "0.1")]
    [InlineData(1.0, "1.0")]
    [InlineData(-2.0, "-2.0")]
    [InlineData(123.456, "123.456")]
    [InlineData(1e22, "1e+22")]
    [InlineData(1e16, "1e+16")]
    [InlineData(9999999999999998.0, "9999999999999998.0")]
    [InlineData(1234567890123456789.0, "1.2345678901234568e+18")]
    [InlineData(0.0001, "0.0001")]
    [InlineData(0.00001, "1e-05")]
    [InlineData(1.5e-300, "1.5e-300")]
    [InlineData(5e-324, "5e-324")]
    [InlineData(double.NaN, "NaN")]
    [InlineData(double.PositiveInfinity, "Infinity")]
    public void FloatsHaveTheShortestDigitsAndAPointOrAnExponent(double value, string expected) =>
        Assert.Equal(expected, AiflowJson.FloatText(value));

    [Fact]
    public void ClrNumbersAreWrittenByTheirType()
    {
        Assert.Equal("[3, 3.0, 0.5, 7]", AiflowJson.Line(new JsonArray(3, 3.0, 0.5m, 7L)));
    }

    [Fact]
    public void WriteIsTextModeUtf8WithoutBomAndLeavesNoTempFile()
    {
        var path = Path.Combine(_dir, "sub", "data.json");
        AiflowJson.Write(path, new JsonObject { ["k"] = "я", ["l"] = new JsonArray(1) });

        var expected = "{\n  \"k\": \"я\",\n  \"l\": [\n    1\n  ]\n}\n";
        if (OperatingSystem.IsWindows())
        {
            expected = expected.Replace("\n", "\r\n", StringComparison.Ordinal);
        }

        Assert.Equal(Encoding.UTF8.GetBytes(expected), File.ReadAllBytes(path));
        Assert.Equal("data.json", Path.GetFileName(Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!))));
    }

    [Fact]
    public void ReadGivesNullForMissingBrokenOrBomFiles()
    {
        var path = Path.Combine(_dir, "x.json");
        Assert.Null(AiflowJson.Read(path));

        File.WriteAllText(path, "{broken");
        Assert.Null(AiflowJson.Read(path));

        File.WriteAllBytes(path, [0xEF, 0xBB, 0xBF, (byte)'{', (byte)'}']);
        Assert.Null(AiflowJson.Read(path));

        File.WriteAllText(path, "{\"a\": 1, \"b\": 2, \"a\": 3}");
        var obj = Assert.IsType<JsonObject>(AiflowJson.Read(path));
        Assert.Equal("{\"a\": 3, \"b\": 2}", AiflowJson.Line(obj)); // the last value, the first place, as json.loads
    }

    [Fact]
    public void LargeIntegersKeepTheirDigitsThroughAReadAndAWrite()
    {
        var path = Path.Combine(_dir, "n.json");
        File.WriteAllText(path, "[123456789012345678901234567890, -0, 1E+2]");
        Assert.Equal("[123456789012345678901234567890, 0, 100.0]", AiflowJson.Line(AiflowJson.Read(path)));
    }
}
