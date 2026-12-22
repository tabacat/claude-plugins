using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Hooks;

namespace Aiflow.Tests.Hooks;

/// <summary>
/// A run of <c>aiflow hook &lt;name&gt;</c> through <see cref="Cli.Run"/>: the payload as JSON on stdin, the answer parsed
/// from stdout (null: no output). Each run must exit 0 with nothing on stderr. The write fence gets its own temp
/// folders: the temporary project itself lies in the system temp folder, where a session may write.
/// </summary>
public abstract class HookCase : CliCase
{
    /// <summary>The session of the tests (<c>SID</c> of the Python tests).</summary>
    protected const string SessionId = "0f3c9a52-1111-4222-8333-444455556666";

    private readonly Func<string> _tempDir = WriteFence.TempDir;
    private readonly Dictionary<string, string?> _tempVars = [];

    protected HookCase()
    {
        Elsewhere = Path.Combine(Tmp, "system-temp");
        Directory.CreateDirectory(Elsewhere);
        WriteFence.TempDir = () => Elsewhere;
        foreach (var name in WriteFence.TempVars)
        {
            _tempVars[name] = Environment.GetEnvironmentVariable(name);
            Environment.SetEnvironmentVariable(name, Elsewhere);
        }
    }

    /// <summary>The temp folder of the fence in the tests.</summary>
    protected string Elsewhere { get; }

    /// <summary>The aiflow home of the tests.</summary>
    protected string Home => Env.AiflowHome;

    /// <summary>The guard file of a session, as the queue writes it.</summary>
    protected void Guard(JsonObject info, string sid = SessionId) => AiflowJson.Write(Path.Combine(Home, "guard", $"{sid}.json"), info);

    /// <summary>Runs the hook and gives its answer, or null when it wrote nothing.</summary>
    protected JsonObject? Hook(string name, JsonObject payload) => HookText(name, AiflowJson.Line(payload)) is { Length: > 0 } text
        ? (JsonObject)AiflowJson.Parse(text)!
        : null;

    /// <summary>Runs the hook with raw stdin and gives its stdout.</summary>
    protected string HookText(string name, string stdin)
    {
        var (code, output, err) = RunWithInput(stdin, "hook", name);
        Assert.Equal(0, code);
        Assert.Equal(string.Empty, err);
        Assert.False(output.EndsWith('\n'));
        return output;
    }

    /// <summary>The <c>hookSpecificOutput</c> of an answer.</summary>
    protected static JsonObject Specific(JsonObject? answer) => (JsonObject)answer!["hookSpecificOutput"]!;

    public override void Dispose()
    {
        WriteFence.TempDir = _tempDir;
        foreach (var (name, value) in _tempVars)
        {
            Environment.SetEnvironmentVariable(name, value);
        }

        base.Dispose();
    }
}
