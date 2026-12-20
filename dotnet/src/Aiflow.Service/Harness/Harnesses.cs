using Aiflow.Core;

namespace Aiflow.Service.Harness;

/// <summary>
/// The registry of the harnesses by name, in registration order. A new harness is one class and one line in
/// <see cref="Registered"/>.
/// </summary>
public sealed class Harnesses
{
    /// <summary>The operation name of <see cref="IHarness.UpdatePlugin"/> in the errors.</summary>
    public const string PluginUpdate = "plugin update";

    /// <summary>The operation name of <see cref="IHarness.InstallPlugin"/> in the errors.</summary>
    public const string PluginInstall = "plugin install";

    /// <summary>The operation name of <see cref="IHarness.InstallMcp"/> in the errors.</summary>
    public const string McpInstall = "mcp install";

    private static readonly Func<HarnessEnv, IHarness>[] Registered =
    [
        env => new ClaudeCodeHarness(env),
        env => new ClaudeDesktopHarness(env),
        env => new CodexHarness(env),
        env => new GeminiHarness(env),
        env => new QwenHarness(env),
        env => new OpenCodeHarness(env),
    ];

    public Harnesses(HarnessEnv env)
    {
        All = [.. Registered.Select(make => make(env))];
    }

    /// <summary>Every harness, in registration order.</summary>
    public IReadOnlyList<IHarness> All { get; }

    /// <summary>The known names, in registration order.</summary>
    public IReadOnlyList<string> Known => [.. All.Select(h => h.Name)];

    /// <summary>The harness <paramref name="name"/>; an unknown name is an error that lists the known ones.</summary>
    public IHarness Get(string name) =>
        All.FirstOrDefault(h => h.Name == name)
        ?? throw new AiflowError(Lang.L($"неизвестный харнесс '{name}'; известные: {KnownText()}",
            $"unknown harness '{name}'; known: {KnownText()}"));

    /// <summary>
    /// The harnesses of <paramref name="names"/> without repeats, in the given order, checked before anything runs: at
    /// least one name, every name known, and every harness has <paramref name="operation"/> (<see cref="PluginUpdate"/>,
    /// <see cref="PluginInstall"/>, <see cref="McpInstall"/>); a refusal names what to use instead.
    /// </summary>
    public IReadOnlyList<IHarness> Resolve(IReadOnlyList<string> names, string operation)
    {
        if (names.Count == 0)
        {
            throw new AiflowError(Lang.L($"укажите харнесс: --harness <имя>; известные: {KnownText()}",
                $"name the harness: --harness <name>; known: {KnownText()}"));
        }

        var output = new List<IHarness>();
        foreach (var name in names.Distinct(StringComparer.Ordinal))
        {
            var harness = Get(name);
            var supported = operation switch
            {
                PluginUpdate => harness.SupportsPluginUpdate,
                PluginInstall => harness.SupportsPluginInstall,
                McpInstall => harness.SupportsMcpInstall,
                _ => throw new ArgumentOutOfRangeException(nameof(operation), operation, null),
            };
            if (!supported)
            {
                throw new AiflowError(Refusal(harness, operation));
            }

            output.Add(harness);
        }

        return output;
    }

    // the harness has no such operation: the reason and what to use instead
    private static string Refusal(IHarness harness, string operation)
    {
        if (operation == McpInstall)
        {
            return StagedHarness.McpWithPlugin(harness.Title, harness.Name);
        }

        var reason = Lang.L($"у харнесса '{harness.Name}' нет операции «{operation}»", $"harness '{harness.Name}' has no operation \"{operation}\"");
        return (harness.Name, operation) switch
        {
            ("claude-code", PluginInstall) => reason + Lang.L(
                "; плагин Claude Code ставится в Claude Code: claude plugin marketplace add <путь или репозиторий>, затем claude plugin install aiflow@<маркетплейс>",
                "; install the Claude Code plugin in Claude Code: claude plugin marketplace add <path or repository>, then claude plugin install aiflow@<marketplace>"),
            ("claude-desktop", _) => reason + Lang.L("; для приложения Claude есть только aiflow mcp install --harness claude-desktop",
                "; the Claude app has only aiflow mcp install --harness claude-desktop"),
            _ => reason,
        };
    }

    private string KnownText() => string.Join(", ", Known);
}
