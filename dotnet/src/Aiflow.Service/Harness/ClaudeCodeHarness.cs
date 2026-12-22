using System.Text.Json;
using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.Harness;

/// <summary>
/// Claude Code (the <c>claude</c> program): the plugin is updated from the marketplace it was installed from (read from
/// <c>claude plugin list --json</c>); the MCP entry is declared by the plugin, or added with <c>claude mcp add</c>
/// at user scope when there is no plugin.
/// </summary>
public sealed class ClaudeCodeHarness(HarnessEnv env) : IHarness
{
    private const string Plugin = "aiflow";
    private const int Timeout = 300;

    // the plugin row of the panel waits for this list: as short as a probe of the tools card
    private const int ListTimeout = 10;

    public string Name => "claude-code";

    public string Title => "Claude Code";

    public bool SupportsPluginUpdate => true;

    public bool IsInstalled() => env.Which("claude") is not null;

    public HarnessStep UpdatePlugin()
    {
        if (env.Which("claude") is not { } exe)
        {
            return HarnessStep.Failed([NoClaude()],
                ["claude plugin marketplace update <marketplace>", $"claude plugin update {Plugin}@<marketplace>"]);
        }

        var (marketplaces, error) = Marketplaces(exe);
        if (error is not null)
        {
            return error;
        }

        if (marketplaces.Count == 0)
        {
            return HarnessStep.Failed([L($"плагин {Plugin} не установлен в Claude Code", $"plugin {Plugin} is not installed in Claude Code")],
                ["claude plugin marketplace add <path or repository of the marketplace>", $"claude plugin install {Plugin}@<marketplace>"]);
        }

        var lines = new List<string>();
        var manual = new List<string>();
        foreach (var marketplace in marketplaces)
        {
            string[][] calls = [["plugin", "marketplace", "update", marketplace], ["plugin", "update", $"{Plugin}@{marketplace}"]];
            for (var i = 0; i < calls.Length; i++)
            {
                var (ok, text) = Claude(exe, calls[i]);
                lines.Add($"claude {string.Join(' ', calls[i])}" + (text.Length > 0 ? ": " + text : string.Empty));
                if (!ok)
                {
                    manual.AddRange(calls[i..].Select(c => "claude " + string.Join(' ', c)));
                    break;
                }
            }
        }

        if (manual.Count > 0)
        {
            return HarnessStep.Failed(lines, manual);
        }

        lines.Add(L("Открытые сессии Claude Code работают со старыми хуками до перезапуска.",
            "Open Claude Code sessions keep the old hooks until they are restarted."));
        return new HarnessStep(true, true, lines, []);
    }

    public HarnessStep InstallMcp()
    {
        JsonObject entry;
        try
        {
            entry = env.McpEntry();
        }
        catch (AiflowError e)
        {
            return HarnessStep.Failed([e.Message], []);
        }

        var command = JsonRead.Str(entry["command"]);
        var args = entry["args"] is JsonArray a ? a.Select(x => JsonRead.Str(x)).ToList() : [];
        string[] add = ["mcp", "add", "--transport", "stdio", "--scope", "user", Plugin, "--", command, .. args];
        var addLine = "claude " + string.Join(' ', add.Select(Quote));
        if (env.Which("claude") is not { } exe)
        {
            return HarnessStep.Failed([NoClaude()], [addLine]);
        }

        var (marketplaces, error) = Marketplaces(exe);
        if (error is not null)
        {
            return error;
        }

        if (marketplaces.Count > 0)
        {
            return HarnessStep.Done(false, L("MCP aiflow объявлен плагином aiflow: ничего не изменено.",
                "The aiflow MCP is declared by the aiflow plugin: nothing changed."));
        }

        if (Claude(exe, ["mcp", "get", Plugin]).Ok)
        {
            return HarnessStep.Done(false, L("MCP aiflow уже добавлен в Claude Code (claude mcp get aiflow).",
                "The aiflow MCP is already in Claude Code (claude mcp get aiflow)."));
        }

        var (ok, text) = Claude(exe, add);
        var line = addLine + (text.Length > 0 ? ": " + text : string.Empty);
        return ok
            ? HarnessStep.Done(true, line, L("Перезапустите сессии Claude Code, чтобы они увидели MCP.",
                "Restart Claude Code sessions so that they see the MCP."))
            : HarnessStep.Failed([line], [addLine]);
    }

    /// <summary>
    /// The installed <c>aiflow@…</c> entry of <c>claude plugin list --json</c> (one quick call): installed, and its version
    /// (a git SHA cut to 7 characters). Null: no <c>claude</c>, or the list did not come.
    /// </summary>
    public PluginEntry? InstalledPlugin()
    {
        if (env.Which("claude") is not { } exe)
        {
            return null;
        }

        var (ok, _) = Claude(exe, ["plugin", "list", "--json"], quiet: true, out var stdout, ListTimeout);
        if (!ok)
        {
            return null;
        }

        try
        {
            if (JsonNode.Parse(stdout) is not JsonArray items)
            {
                return null;
            }

            var entry = items.OfType<JsonObject>()
                .FirstOrDefault(o => JsonRead.AsString(o["id"]) is { } id && id.StartsWith(Plugin + "@", StringComparison.Ordinal));
            return entry is null ? new PluginEntry(false, null) : new PluginEntry(true, ShortVersion(JsonRead.AsString(entry["version"])));
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>A git SHA cut to 7 characters; another version as it is; empty or missing is null.</summary>
    public static string? ShortVersion(string? version)
    {
        var v = version?.Trim();
        if (string.IsNullOrEmpty(v))
        {
            return null;
        }

        return v.Length >= 12 && v.All(Uri.IsHexDigit) ? v[..7] : v;
    }

    /// <summary>The marketplaces of the installed <c>aiflow@…</c> entries, without repeats, or the failed step.</summary>
    private (List<string> Marketplaces, HarnessStep? Error) Marketplaces(string exe)
    {
        string[] list = ["plugin", "list", "--json"];
        var (ok, text) = Claude(exe, list, quiet: true, out var stdout);
        if (!ok)
        {
            return ([], HarnessStep.Failed([$"claude {string.Join(' ', list)}: {text}"], ["claude " + string.Join(' ', list)]));
        }

        try
        {
            var output = new List<string>();
            if (JsonNode.Parse(stdout) is JsonArray items)
            {
                foreach (var item in items)
                {
                    var id = item is JsonObject o ? JsonRead.AsString(o["id"]) : null;
                    if (id is not null && id.StartsWith(Plugin + "@", StringComparison.Ordinal) && id.Length > Plugin.Length + 1
                        && !output.Contains(id[(Plugin.Length + 1)..]))
                    {
                        output.Add(id[(Plugin.Length + 1)..]);
                    }
                }

                return (output, null);
            }
        }
        catch (JsonException)
        {
            // the answer is not JSON: the error below
        }

        return ([], HarnessStep.Failed([L("claude plugin list --json: ответ не массив JSON", "claude plugin list --json: the answer is not a JSON array")],
            ["claude " + string.Join(' ', list)]));
    }

    private (bool Ok, string Text) Claude(string exe, IReadOnlyList<string> args) => Claude(exe, args, quiet: false, out _);

    /// <summary>Runs <c>claude</c>: ok and the output (with <paramref name="quiet"/> only stderr on failure).</summary>
    private (bool Ok, string Text) Claude(string exe, IReadOnlyList<string> args, bool quiet, out string stdout, int timeout = Timeout)
    {
        stdout = string.Empty;
        try
        {
            var r = env.Run([exe, .. args], null, timeout, env.ClaudeEnvironment());
            stdout = r.Stdout;
            var text = (quiet ? r.Stderr : r.Stdout + "\n" + r.Stderr).Trim();
            return (r.ExitCode == 0, r.ExitCode == 0 ? text : $"exit {r.ExitCode}" + (text.Length > 0 ? ": " + text : string.Empty));
        }
        catch (Exception e) when (e is IOException or RunTimeoutException or System.ComponentModel.Win32Exception
            or InvalidOperationException or UnauthorizedAccessException)
        {
            return (false, e.Message);
        }
    }

    private static string NoClaude() => L("программа claude не найдена в PATH", "the claude program is not found on PATH");

    private static string Quote(string s) => s.Length > 0 && !s.Any(c => char.IsWhiteSpace(c) || c is '"' or '\'') ? s : "\"" + s + "\"";
}
