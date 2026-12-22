using System.Runtime.CompilerServices;
using Aiflow.Core;

namespace Aiflow.Testing;

/// <summary>
/// Tests do not reach a real <c>claude</c>, <c>gh</c>, <c>opencode</c> or another agent CLI of the catalogue (<c>codex</c>,
/// <c>gemini</c>, <c>qwen</c>, <c>agy</c>, <c>cursor-agent</c>): for them these programs do not exist, as on
/// the CI machine (<c>REAL_TOOLS</c> of <c>tests/helpers.py</c>). A test that needs one passes a fake
/// <see cref="RunProcess"/>, a fake <see cref="Tools.Sessions.IAgentCli"/> or a fake <see cref="Tools.IGh"/>.
/// </summary>
public static class ToolGuard
{
    /// <summary><c>REAL_TOOLS</c>.</summary>
    public static readonly IReadOnlySet<string> RealTools = new HashSet<string>(StringComparer.Ordinal)
    {
        "claude", "gh", "opencode", "opencode-cli", "codex", "gemini", "qwen", "agy", "cursor-agent",
    };

    /// <summary>Sets <see cref="ProcessRunner.Refuse"/>. Each test project calls it from its own module initializer.</summary>
    public static void Install() => ProcessRunner.Refuse = program => RealTools.Contains(ToolName(program));

    /// <summary><c>_tool_name</c>: the program name without its folder and a <c>.exe</c>/<c>.cmd</c>/<c>.bat</c> extension.</summary>
    public static string ToolName(string program)
    {
        var name = program.Trim().Replace('\\', '/');
        name = name[(name.LastIndexOf('/') + 1)..].ToLowerInvariant();
        return name.EndsWith(".exe", StringComparison.Ordinal) || name.EndsWith(".cmd", StringComparison.Ordinal)
            || name.EndsWith(".bat", StringComparison.Ordinal)
            ? name[..name.LastIndexOf('.')]
            : name;
    }

#pragma warning disable CA2255 // the guard must be on before any test of an assembly that loads this library
    [ModuleInitializer]
    internal static void OnLoad() => Install();
#pragma warning restore CA2255
}
