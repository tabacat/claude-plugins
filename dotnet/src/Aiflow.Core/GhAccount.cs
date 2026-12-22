using System.Collections;
using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Aiflow.Core;

/// <summary>
/// The <c>gh</c> account of a project (<c>gh_account_for</c>, <c>gh_token</c>, <c>is_gh</c>, <c>gh_account_env</c>,
/// <c>GH_LOGIN_RE</c>, <c>GH_TOKEN_TTL</c> of <c>aiflow_core.py</c>): gh of aiflow and of the task sessions runs as the
/// project's account, not as the active account of gh.
/// </summary>
public static partial class GhAccount
{
    /// <summary><c>GH_TOKEN_TTL</c>: a token from gh is read again after 10 minutes (it may be refreshed).</summary>
    public const int TokenTtlSeconds = 600;

    private static readonly ConcurrentDictionary<string, (DateTimeOffset At, string Token)> Tokens = new();

    /// <summary><c>GH_LOGIN_RE</c>: a GitHub login (it goes into a shell command: letters, digits, hyphen only).</summary>
    [GeneratedRegex("^[A-Za-z0-9](?:[A-Za-z0-9-]{0,38})$", RegexOptions.CultureInvariant)]
    public static partial Regex LoginRegex();

    /// <summary>
    /// <c>gh_account_for</c>: <c>gh_account</c> of the project whose folder (or worktree <c>.claude/worktrees/&lt;id&gt;</c>)
    /// holds <paramref name="start"/>: the first <c>.aiflow/config.json</c> upwards. "" when it is not set or not a
    /// valid login.
    /// </summary>
    public static string For(string? start)
    {
        if (string.IsNullOrEmpty(start))
        {
            return string.Empty;
        }

        string here;
        try
        {
            here = RealPath.Resolve(start);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return string.Empty;
        }

        for (var d = here; d is not null; d = Path.GetDirectoryName(d))
        {
            var cfg = Path.Combine(d, ".aiflow", "config.json");
            if (!File.Exists(cfg))
            {
                continue;
            }

            JsonNode? data;
            try
            {
                data = AiflowJson.Parse(File.ReadAllText(cfg));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException
                or ArgumentException)
            {
                return string.Empty;
            }

            if (JsonRead.Truthy(data) && data is not JsonObject)
            {
                return string.Empty; // AttributeError of .get on a list or a value
            }

            var login = JsonRead.Str(JsonRead.Or((data as JsonObject)?["gh_account"], string.Empty)).Trim();
            return LoginRegex().IsMatch(login) ? login : string.Empty;
        }

        return string.Empty;
    }

    /// <summary>
    /// <c>gh_token</c>: the token of <paramref name="login"/> from gh (<c>gh auth token --user</c>), cached for
    /// <see cref="TokenTtlSeconds"/>; "" when the account is not signed in to gh. <paramref name="run"/> replaces the
    /// call of gh (default: <see cref="ProcessRunner.Start"/>, without the account layer).
    /// </summary>
    public static string Token(string login, RunProcess? run = null, TimeProvider? clock = null)
    {
        var now = Time.Now(clock);
        if (Tokens.TryGetValue(login, out var hit) && (now - hit.At).TotalSeconds < TokenTtlSeconds)
        {
            return hit.Token;
        }

        var gh = ProcessRunner.Which("gh") ?? "gh";
        ProcessResult p;
        try
        {
            p = (run ?? StartDirect)([gh, "auth", "token", "--hostname", "github.com", "--user", login], null, 30, null);
        }
        catch (Exception e) when (e is FileNotFoundException or RunTimeoutException or AiflowError
            or System.ComponentModel.Win32Exception or IOException)
        {
            return string.Empty;
        }

        var token = p.ExitCode == 0 ? p.Stdout.Trim() : string.Empty;
        if (token.Length > 0)
        {
            Tokens[login] = (now, token);
        }

        return token;
    }

    /// <summary>Forgets the cached tokens (<c>_gh_tokens.clear()</c> of the tests).</summary>
    public static void ForgetTokens() => Tokens.Clear();

    /// <summary><c>is_gh</c>: the program is gh (file stem, any case).</summary>
    public static bool IsGh(string exe) => Path.GetFileNameWithoutExtension(exe).ToLowerInvariant() == "gh";

    /// <summary>
    /// <c>gh_account_env</c>: the environment of a gh call in a project with <c>gh_account</c>: <c>GH_TOKEN</c> of that
    /// account, unless a token is already given (the review bot). Returns the environment (null: inherit) and an
    /// error: the account is not signed in, and gh must not run, or it would silently act as the active account.
    /// <paramref name="token"/> replaces <see cref="Token"/>.
    /// </summary>
    public static (IReadOnlyDictionary<string, string>? Env, string Error) Env(IReadOnlyList<string> cmd, string? cwd,
        IReadOnlyDictionary<string, string>? env, Func<string, string>? token = null)
    {
        var hasToken = env is null ? Environment.GetEnvironmentVariable("GH_TOKEN") is not null : env.ContainsKey("GH_TOKEN");
        if (cmd.Count == 0 || !IsGh(cmd[0]) || hasToken)
        {
            return (env, string.Empty);
        }

        var login = For(cwd);
        if (login.Length == 0)
        {
            return (env, string.Empty);
        }

        var value = (token ?? (l => Token(l)))(login);
        if (value.Length == 0)
        {
            return (env, Lang.L(
                $"aiflow: аккаунт gh «{login}» (gh_account в .aiflow/config.json) не авторизован: "
                + "gh auth login, затем gh auth switch обратно на прежний аккаунт",
                $"aiflow: the gh account '{login}' (gh_account in .aiflow/config.json) is not signed in: "
                + "gh auth login, then gh auth switch back to the previous account"));
        }

        var output = env is null ? CurrentEnvironment() : new Dictionary<string, string>(env);
        output["GH_TOKEN"] = value;
        return (output, string.Empty);
    }

    /// <summary><c>dict(os.environ)</c>: the environment of this process (keys case-insensitive on Windows).</summary>
    public static Dictionary<string, string> CurrentEnvironment()
    {
        var env = new Dictionary<string, string>(OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (DictionaryEntry e in Environment.GetEnvironmentVariables())
        {
            env[(string)e.Key] = (string?)e.Value ?? string.Empty;
        }

        return env;
    }

    private static ProcessResult StartDirect(IReadOnlyList<string> cmd, string? cwd, int timeoutSeconds,
        IReadOnlyDictionary<string, string>? env) => ProcessRunner.Start(cmd, cwd, timeoutSeconds, env);
}
