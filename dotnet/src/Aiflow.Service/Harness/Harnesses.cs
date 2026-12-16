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

    private static readonly Func<HarnessEnv, IHarness>[] Registered =
    [
        env => new ClaudeCodeHarness(env),
        env => new ClaudeDesktopHarness(env),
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
    /// least one name, every name known, and with <paramref name="pluginUpdate"/> every harness has a plugin to update.
    /// </summary>
    public IReadOnlyList<IHarness> Resolve(IReadOnlyList<string> names, bool pluginUpdate)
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
            if (pluginUpdate && !harness.SupportsPluginUpdate)
            {
                throw new AiflowError(Lang.L($"у харнесса '{name}' нет операции «{PluginUpdate}»",
                    $"harness '{name}' has no operation \"{PluginUpdate}\""));
            }

            output.Add(harness);
        }

        return output;
    }

    private string KnownText() => string.Join(", ", Known);
}
