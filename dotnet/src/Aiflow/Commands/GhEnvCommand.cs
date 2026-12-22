using System.Text;
using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow gh-env --hook</c> (<c>gh_env_line</c>, <c>cmd_gh_env</c> of <c>aiflow.py</c>): the SessionStart hook. In a
/// project with <c>gh_account</c>, gh in the session (and in its worktree) runs as that account. Background sessions do
/// not inherit the environment of aiflow, so <c>GH_TOKEN</c> cannot be passed to them: only through
/// <c>CLAUDE_ENV_FILE</c>, which Claude Code sources before each Bash command of the session.
/// </summary>
public static class GhEnvCommand
{
    public static int Run(CliContext c)
    {
        var data = c.Seams.StdinIsTerminal() ? null : Input(c.ReadStdin());
        var cwd = data?["cwd"] is { } given && JsonRead.Truthy(given) ? JsonRead.Str(given) : c.Seams.CurrentDirectory();
        var login = GhAccount.For(cwd);
        var target = c.Seams.Environment("CLAUDE_ENV_FILE");
        if (login.Length > 0 && !string.IsNullOrEmpty(target))
        {
            File.AppendAllText(target, Line(login), new UTF8Encoding(false));
        }

        return 0;
    }

    /// <summary>
    /// <c>gh_env_line</c>: the line for <c>CLAUDE_ENV_FILE</c>: gh in the Bash of the session runs as
    /// <paramref name="login"/>. A function, not <c>export GH_TOKEN</c>: the token is not written to the file, gh gives
    /// it at the time of the call. When it cannot, gh does not run at all: it would silently run as the active
    /// account, which is what <c>gh_account</c> prevents.
    /// </summary>
    public static string Line(string login)
    {
        var msg = L($"aiflow: аккаунт gh {login} (gh_account проекта) не авторизован: gh auth login",
            $"aiflow: the gh account {login} (gh_account of the project) is not signed in: gh auth login");
        return $"gh() {{ local _t; _t=\"$(command gh auth token --hostname github.com --user {login} 2>/dev/null)\" "
            + $"&& [ -n \"$_t\" ] || {{ echo '{msg}' >&2; return 1; }}; GH_TOKEN=\"$_t\" command gh \"$@\"; }}; "
            + "export -f gh 2>/dev/null || true\n";
    }

    // the input of the hook; not JSON, or not an object, is {}
    private static JsonObject? Input(string text)
    {
        try
        {
            return AiflowJson.Parse(text.Length > 0 ? text : "{}") as JsonObject;
        }
        catch (Exception e) when (e is System.Text.Json.JsonException or ArgumentException)
        {
            return null;
        }
    }
}
