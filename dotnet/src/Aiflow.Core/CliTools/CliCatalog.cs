namespace Aiflow.Core.CliTools;

/// <summary>
/// An agent CLI that aiflow knows: how to find it, how to install it, and how to ask it for its version, its login and
/// its models. Every probe is data: a wrong command is a one-line fix here.
/// </summary>
/// <param name="Id">The key in <c>tools</c> of the service file: <c>claude</c>, <c>opencode</c>, …</param>
/// <param name="Name">The name a user reads: <c>Claude Code</c>.</param>
/// <param name="Abbr">Two letters for the icon of the row.</param>
/// <param name="Exes">The program names looked for on PATH, in order.</param>
/// <param name="Install">The install command (other systems).</param>
/// <param name="InstallWindows">The install command on Windows; null: the same as <paramref name="Install"/>.</param>
/// <param name="VersionArgs">The arguments that print the version.</param>
/// <param name="LoginArgs">The arguments of a non-interactive login check (exit 0: signed in); null: not checked.</param>
/// <param name="LoginCommand">The arguments of the interactive login (an empty list: the program itself).</param>
/// <param name="ModelsArgs">The arguments that list the models, one per line; null: no such command.</param>
/// <param name="FixedModels">The models when there is no models command.</param>
/// <param name="DefaultOn">Enabled when found and the service file says nothing.</param>
public sealed record CliToolSpec(
    string Id,
    string Name,
    string Abbr,
    IReadOnlyList<string> Exes,
    string Install,
    string? InstallWindows,
    IReadOnlyList<string> VersionArgs,
    IReadOnlyList<string>? LoginArgs,
    IReadOnlyList<string> LoginCommand,
    IReadOnlyList<string>? ModelsArgs,
    IReadOnlyList<string> FixedModels,
    bool DefaultOn)
{
    /// <summary>
    /// The effort levels the CLI takes (without "" — the tool's default, always allowed); null: effort is not
    /// configurable, and no effort flag is ever passed to it.
    /// </summary>
    public IReadOnlyList<string>? Efforts { get; init; }

    /// <summary>The CLI can run the session roles (planner, worker, …): Claude Code and the CLIs aiflow hosts.</summary>
    public bool Session { get; init; }

    /// <summary>The CLI can run the reviewer and the plan check (one non-interactive, read-only run).</summary>
    public bool Reviews { get; init; } = true;

    /// <summary>The install command for <paramref name="platform"/> (<c>windows</c>, <c>macos</c>, <c>linux</c>).</summary>
    public string InstallFor(string platform) => platform == "windows" && InstallWindows is not null ? InstallWindows : Install;
}

/// <summary>The states of a CLI in the panel.</summary>
public static class CliStates
{
    /// <summary>Found, answers, signed in (or the login is not checked).</summary>
    public const string Ok = "ok";

    /// <summary>Found, but the login check says it is not signed in.</summary>
    public const string Login = "login";

    /// <summary>Not found on this machine.</summary>
    public const string Missing = "missing";

    /// <summary>Found, but the version probe failed or did not answer in time.</summary>
    public const string Error = "error";

    /// <summary>Found and disabled: aiflow does not run it.</summary>
    public const string Off = "off";
}

/// <summary>The catalogue of the agent CLIs aiflow knows, in the order of the panel.</summary>
public static class CliCatalog
{
    public const string Claude = "claude";

    public const string Opencode = "opencode";

    public const string Codex = "codex";

    public const string Qwen = "qwen";

    public const string Antigravity = "antigravity";

    public const string Cursor = "cursor";

    /// <summary>The prefix of the id of a CLI the user added.</summary>
    public const string CustomPrefix = "custom-";

    /// <summary>The session roles of a project (they run in a session of a CLI with <see cref="CliToolSpec.Session"/>).</summary>
    public static readonly IReadOnlyList<string> SessionRoles = ["planner", "designer", "worker", "discuss", "ask", "coordinator", "goal"];

    /// <summary>The reviewer role: one non-interactive run of any CLI.</summary>
    public const string Reviewer = "reviewer";

    public static readonly IReadOnlyList<CliToolSpec> All =
    [
        new(Claude, "Claude Code", "CC", ["claude"],
            "npm install -g @anthropic-ai/claude-code", null,
            ["--version"], ["auth", "status"], ["auth", "login"], null,
            [.. ProjectOptions.ClaudeModels.Select(m => m.Id)], DefaultOn: true)
        { Efforts = Models.Efforts, Session = true },

        // `opencode run --variant` takes the model's reasoning variant; an installed opencode without the flag has no
        // effort (Core.Opencode.TakesVariant: the detector row, the save check and the reviewer run follow it);
        // sessions in aiflow's own host (Aiflow.Tools.Sessions.OpencodeCli): `opencode run --format json`
        new(Opencode, "opencode", "oc", ["opencode"],
            "npm i -g opencode-ai@latest", null,
            ["--version"], null, ["auth", "login"], ["models"], [], DefaultOn: true)
        { Efforts = ["low", "medium", "high"], Session = true },
        // sessions in aiflow's own host (Aiflow.Tools.Sessions.CodexCli): `codex exec --json`, then `codex resume`
        new(Codex, "Codex", "Cx", ["codex"],
            "npm install -g @openai/codex", null,
            ["--version"], ["login", "status"], ["login"], null, [], DefaultOn: false)
        { Efforts = ["minimal", "low", "medium", "high", "xhigh"], Session = true },
        // sessions in the holder (Aiflow.Tools.Sessions.QwenCli): `qwen --acp`
        new(Qwen, "Qwen Code", "Qw", ["qwen"],
            "npm install -g @qwen-code/qwen-code@latest", null,
            ["--version"], null, [], null, [], DefaultOn: false)
        { Session = true },
        // the successor of Gemini CLI for consumer accounts; sessions in aiflow's own host
        // (Aiflow.Tools.Sessions.AntigravityCli); no read-only one-shot run for the reviewer
        new(Antigravity, "Antigravity CLI", "Ag", ["agy"],
            "curl -fsSL https://antigravity.google/cli/install.sh | bash", "irm https://antigravity.google/cli/install.ps1 | iex",
            ["--version"], ["login", "--status"], ["login"], ["models"], [], DefaultOn: false)
        { Efforts = ["low", "medium", "high", "xhigh", "max"], Session = true, Reviews = false },
        // sessions in the holder (Aiflow.Tools.Sessions.CursorCli): `cursor-agent acp`; not offered as the reviewer: how
        // it runs read-only is not checked on a real installation
        new(Cursor, "Cursor CLI", "Cu", ["cursor-agent"],
            "curl https://cursor.com/install -fsS | bash", "irm 'https://cursor.com/install?win32=true' | iex",
            ["--version"], ["status"], ["login"], ["models"], [], DefaultOn: false)
        { Session = true, Reviews = false },
    ];

    /// <summary>The CLI of <paramref name="id"/>, or null.</summary>
    public static CliToolSpec? Find(string? id) => All.FirstOrDefault(t => t.Id == id);

    /// <summary>
    /// Where the CLI is on this machine, or null: a PATH lookup only, no process. OpenCode is found as aiflow runs it
    /// (<see cref="Core.Opencode.Exe"/>: the service file, the desktop app, PATH).
    /// </summary>
    public static string? Locate(CliToolSpec spec, Func<string, string?> which) =>
        spec.Id == Opencode ? Core.Opencode.Exe(which) : spec.Exes.Select(which).FirstOrDefault(p => p is not null);

    /// <summary>The name of a role in a refusal.</summary>
    public static string RoleName(string role) => role switch
    {
        "planner" => Lang.L("планировщик", "planner"),
        "designer" => Lang.L("дизайнер", "designer"),
        "worker" => Lang.L("исполнитель", "worker"),
        "discuss" => Lang.L("обсуждение идеи", "idea discussion"),
        "ask" => Lang.L("вопрос о коде", "question about the code"),
        "coordinator" => Lang.L("координатор", "coordinator"),
        "goal" => Lang.L("цель", "goal"),
        "reviewer" => Lang.L("ревьюер", "reviewer"),
        _ => role,
    };
}
