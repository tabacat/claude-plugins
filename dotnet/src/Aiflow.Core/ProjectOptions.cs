using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>The kind of a project option: how the settings window edits it and how a new value is checked.</summary>
public enum OptionKind
{
    /// <summary>One of <see cref="ProjectOption.Choices"/> (a segmented control).</summary>
    Choice,

    /// <summary>A whole number not below <see cref="ProjectOption.Min"/>.</summary>
    Number,

    /// <summary>One line of text.</summary>
    Text,

    /// <summary>true or false (a switch).</summary>
    Switch,

    /// <summary>A list of lines.</summary>
    List,

    /// <summary>The model of a role in the tool of <see cref="ProjectOption.ToolKey"/>.</summary>
    Model,

    /// <summary>The effort of a role: empty (the tool's default) or one of the levels of the tool of <see cref="ProjectOption.ToolKey"/>.</summary>
    Effort,

    /// <summary>The CLI of a role: an id of the registry (<c>claude</c>, <c>opencode</c>, <c>custom-…</c>).</summary>
    Tool,

    /// <summary>The attached folders of the project (<see cref="AttachedFolders"/>): a list of objects.</summary>
    Folders,
}

/// <summary>A value of a <see cref="OptionKind.Choice"/> option and its label.</summary>
public sealed record OptionChoice(JsonNode Value, string Ru, string En);

/// <summary>
/// One key of <c>.aiflow/config.json</c> as the settings window shows it. A nested key is dotted:
/// <c>worker_model.trivial</c>, <c>labels.retry</c>.
/// </summary>
public sealed record ProjectOption(string Key, OptionKind Kind)
{
    public IReadOnlyList<OptionChoice> Choices { get; init; } = [];

    public long Min { get; init; }

    public string UnitRu { get; init; } = string.Empty;

    public string UnitEn { get; init; } = string.Empty;

    /// <summary>Text: a command or a name, shown in a monospace font.</summary>
    public bool Mono { get; init; }

    /// <summary>Text: the width of the field in pixels.</summary>
    public int Width { get; init; } = 320;

    public string PlaceholderRu { get; init; } = string.Empty;

    public string PlaceholderEn { get; init; } = string.Empty;

    /// <summary>The caption before the control when a field has several.</summary>
    public string CapRu { get; init; } = string.Empty;

    public string CapEn { get; init; } = string.Empty;

    /// <summary>List: the text of an empty list.</summary>
    public string EmptyRu { get; init; } = string.Empty;

    public string EmptyEn { get; init; } = string.Empty;

    public int MaxLength { get; init; } = 1000;

    /// <summary>Text: an empty value is refused.</summary>
    public bool Required { get; init; }

    /// <summary>Text: a git branch name (<see cref="BranchName"/>).</summary>
    public bool Branch { get; init; }

    /// <summary>Text: a folder inside the repository (<see cref="DesignStage.IsInnerDir"/>).</summary>
    public bool InnerDir { get; init; }

    /// <summary>Model and effort: the key of the tool option of the same row (<c>worker_tool.trivial</c>).</summary>
    public string ToolKey { get; init; } = string.Empty;

    /// <summary>Tool: the role runs in a session, so only a CLI with <see cref="CliTools.CliToolSpec.Session"/> fits.</summary>
    public bool Session { get; init; }

    /// <summary>
    /// A command that runs on the machine, or a rule of approval and merge: it is changed only on the machine of the
    /// project, the aiflow server does not see or change it.
    /// </summary>
    public bool LocalOnly { get; init; }

    /// <summary>
    /// The key has no built-in default: it is not in <see cref="Settings.DefaultConfig"/>, an absent key means "none"
    /// (the attached folders).
    /// </summary>
    public bool NoDefault { get; init; }
}

/// <summary>A row of the settings window: a label, a hint and the keys it edits.</summary>
public sealed record OptionField(string LabelRu, string LabelEn, string HintRu, string HintEn, IReadOnlyList<ProjectOption> Options)
{
    /// <summary>Only a project has it (its description, branch, commands); defaults for all projects would not.</summary>
    public bool ProjectOnly { get; init; }

    /// <summary>The group of its section (<see cref="OptionSection.Groups"/>); empty in a section without groups.</summary>
    public string Group { get; init; } = string.Empty;

    /// <summary><c>role</c> (a tool, a model and an effort), <c>list</c>, <c>folders</c> or <c>controls</c>.</summary>
    public string Kind => Options.Any(o => o.Kind == OptionKind.Model) ? "role"
        : Options.Any(o => o.Kind == OptionKind.List) ? "list"
        : Options.Any(o => o.Kind == OptionKind.Folders) ? "folders" : "controls";
}

/// <summary>A titled group of the fields of a section; the menu shows it under the section.</summary>
public sealed record OptionGroup(string Id, string TitleRu, string TitleEn);

/// <summary>A section of the menu of the settings window.</summary>
public sealed record OptionSection(string Id, string TitleRu, string TitleEn, string IntroRu, string IntroEn, IReadOnlyList<OptionField> Fields)
{
    /// <summary>The groups in the order of the window; empty: the fields are one list.</summary>
    public IReadOnlyList<OptionGroup> Groups { get; init; } = [];
}

/// <summary>
/// Every option of <c>.aiflow/config.json</c> that the project settings window edits: its section, kind, limits and
/// texts. The built-in default of a key is the one of <see cref="Settings.DefaultConfig"/>. Each default key is in
/// exactly one field; the test of this class checks it.
/// </summary>
public static partial class ProjectOptions
{
    /// <summary>The Claude Code models the role rows offer; a full id from the file is kept and shown as it is.</summary>
    public static readonly IReadOnlyList<(string Id, string Label)> ClaudeModels =
        [("opus", "Opus"), ("sonnet", "Sonnet"), ("haiku", "Haiku"), ("fable", "Fable")];

    public static readonly IReadOnlyList<OptionSection> Sections = Build();

    /// <summary>Every option, in the order of the window.</summary>
    public static readonly IReadOnlyList<ProjectOption> All =
        [.. Sections.SelectMany(s => s.Fields).SelectMany(f => f.Options)];

    private static readonly Dictionary<string, ProjectOption> ByKey = All.ToDictionary(o => o.Key, StringComparer.Ordinal);

    /// <summary>
    /// The top keys of the <see cref="OptionField.ProjectOnly"/> fields (<c>description</c>, <c>base_branch</c>, …): they have
    /// no default for all projects, the service file never gives them.
    /// </summary>
    public static readonly IReadOnlySet<string> ProjectOnlyKeys = Sections.SelectMany(s => s.Fields).Where(f => f.ProjectOnly)
        .SelectMany(f => f.Options).Select(o => Top(o.Key)).ToHashSet(StringComparer.Ordinal);

    /// <summary>The option of <paramref name="key"/>; false for a key the window does not edit.</summary>
    public static bool TryGet(string key, out ProjectOption option) => ByKey.TryGetValue(key, out option!);

    /// <summary>The key is only a project's own (<see cref="ProjectOnlyKeys"/>); a dotted key by its top key.</summary>
    public static bool IsProjectOnly(string key) => ProjectOnlyKeys.Contains(Top(key));

    private static string Top(string key) => key.IndexOf('.', StringComparison.Ordinal) is var dot and >= 0 ? key[..dot] : key;

    /// <summary>The value of a dotted key in a config; a string where the default is a dictionary applies to every sub-key.</summary>
    public static JsonNode? Get(JsonObject cfg, string key)
    {
        var dot = key.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            return cfg[key];
        }

        var top = cfg[key[..dot]];
        return top is JsonObject sub ? sub[key[(dot + 1)..]] : top;
    }

    /// <summary>The file sets the key itself (for a nested key: the sub-key, or a scalar in place of the dictionary).</summary>
    public static bool IsSet(JsonObject user, string key)
    {
        var dot = key.IndexOf('.', StringComparison.Ordinal);
        if (dot < 0)
        {
            return user.ContainsKey(key);
        }

        var top = key[..dot];
        return user.ContainsKey(top) && (user[top] is not JsonObject sub || sub.ContainsKey(key[(dot + 1)..]));
    }

    /// <summary>The path of the service file of the defaults as the window shows it.</summary>
    public const string DefaultsFile = "~/.aiflow/config.json";

    /// <summary>
    /// The data of the settings window: the sections with the texts of the current language and every option with its
    /// value, default and whether the file sets it. <paramref name="local"/> false (the aiflow server) leaves out the
    /// <see cref="ProjectOption.LocalOnly"/> options. <paramref name="defaults"/>: the value a key takes when the file
    /// does not set it (for a project: built-in ← service file; for the defaults: built-in). <paramref name="defaultsMode"/>:
    /// the window edits the defaults for all projects, without the <see cref="OptionField.ProjectOnly"/> fields.
    /// </summary>
    public static JsonObject Snapshot(JsonObject cfg, JsonObject user, bool local, JsonObject defaults, bool defaultsMode = false)
    {
        var options = new JsonArray();
        foreach (var o in All.Where(o => (local || !o.LocalOnly) && !(defaultsMode && IsProjectOnly(o.Key))))
        {
            options.Add(new JsonObject
            {
                ["key"] = o.Key,
                ["value"] = Get(cfg, o.Key)?.DeepClone(),
                ["default"] = Get(defaults, o.Key)?.DeepClone(),
                ["is_set"] = IsSet(user, o.Key),
            });
        }

        return new JsonObject
        {
            ["file"] = defaultsMode ? DefaultsFile : ".aiflow/config.json",
            ["mode"] = defaultsMode ? "defaults" : "project",
            ["sections"] = Describe(local, defaultsMode),
            ["claude_models"] = new JsonArray([.. ClaudeModels.Select(m => (JsonNode?)new JsonArray(m.Id, m.Label))]),
            ["efforts"] = new JsonArray([.. Models.Efforts.Select(e => (JsonNode?)e)]),
            ["options"] = options,
        };
    }

    /// <summary>
    /// The sections and fields with the texts of the current language (<see cref="Lang.L"/>); <paramref name="defaultsMode"/>
    /// leaves out the <see cref="OptionField.ProjectOnly"/> fields.
    /// </summary>
    public static JsonArray Describe(bool local, bool defaultsMode = false)
    {
        var sections = new JsonArray();
        foreach (var s in Sections)
        {
            var fields = new JsonArray();
            var groups = new HashSet<string>(StringComparer.Ordinal);
            foreach (var f in s.Fields)
            {
                var shown = f.Options.Where(o => local || !o.LocalOnly).ToList();
                if (shown.Count == 0 || (defaultsMode && f.ProjectOnly))
                {
                    continue;
                }

                var field = new JsonObject
                {
                    ["label"] = Lang.L(f.LabelRu, f.LabelEn),
                    ["hint"] = Lang.L(f.HintRu, f.HintEn),
                    ["kind"] = f.Kind,
                    ["project_only"] = f.ProjectOnly,
                    ["controls"] = new JsonArray([.. shown.Select(o => (JsonNode?)Control(o))]),
                };
                if (f.Group.Length > 0)
                {
                    field["group"] = f.Group;
                    groups.Add(f.Group);
                }

                fields.Add(field);
            }

            if (fields.Count > 0)
            {
                var section = new JsonObject
                {
                    ["id"] = s.Id,
                    ["title"] = Lang.L(s.TitleRu, s.TitleEn),
                    ["intro"] = Lang.L(s.IntroRu, s.IntroEn),
                    ["fields"] = fields,
                };
                if (groups.Count > 0)
                {
                    section["groups"] = new JsonArray([.. s.Groups.Where(g => groups.Contains(g.Id))
                        .Select(g => (JsonNode?)new JsonObject { ["id"] = g.Id, ["title"] = Lang.L(g.TitleRu, g.TitleEn) })]);
                }

                sections.Add(section);
            }
        }

        return sections;
    }

    private static JsonObject Control(ProjectOption o)
    {
        var c = new JsonObject
        {
            ["key"] = o.Key,
            ["kind"] = o.Kind switch
            {
                OptionKind.Choice => "seg",
                OptionKind.Number => "num",
                OptionKind.Text => "text",
                OptionKind.Switch => "bool",
                OptionKind.List => "list",
                OptionKind.Model => "model",
                OptionKind.Tool => "tool",
                OptionKind.Folders => "folders",
                _ => "effort",
            },
        };
        if (o.Kind == OptionKind.Choice)
        {
            c["choices"] = new JsonArray([.. o.Choices.Select(x => (JsonNode?)new JsonObject
            {
                ["value"] = x.Value.DeepClone(),
                ["label"] = Lang.L(x.Ru, x.En),
            })]);
        }

        if (o.Kind == OptionKind.Number)
        {
            c["min"] = o.Min;
            c["unit"] = Lang.L(o.UnitRu, o.UnitEn);
        }

        if (o.Kind is OptionKind.Text or OptionKind.List)
        {
            c["mono"] = o.Mono;
            c["width"] = o.Width;
            c["placeholder"] = Lang.L(o.PlaceholderRu, o.PlaceholderEn);
            c["max"] = o.MaxLength;
        }

        if (o.CapRu.Length > 0)
        {
            c["cap"] = Lang.L(o.CapRu, o.CapEn);
        }

        if (o.Kind == OptionKind.List)
        {
            c["empty"] = Lang.L(o.EmptyRu, o.EmptyEn);
        }

        if (o.Kind is OptionKind.Model or OptionKind.Effort)
        {
            c["tool_key"] = o.ToolKey;
        }

        if (o.Kind == OptionKind.Model)
        {
            c["required"] = o.Required;
        }

        if (o.Kind == OptionKind.Tool)
        {
            c["session"] = o.Session;
        }

        return c;
    }

    /// <summary>The built-in tool of the row of a model or effort option (<c>claude</c> for the session roles).</summary>
    public static string DefaultTool(ProjectOption option) =>
        JsonRead.Str(JsonRead.Or(Get(Settings.DefaultConfig(), option.ToolKey), JsonValue.Create(CliTools.CliCatalog.Claude)));

    /// <summary>
    /// Checks a new value of <paramref name="option"/>: the error text, or null and the value to write (text trimmed,
    /// a choice in its own type: <c>require_ci</c> keeps true and false as booleans). <paramref name="tool"/>: the
    /// tool the row of a model or effort option will have (null: the built-in one); <paramref name="toolName"/>: its
    /// name for a refusal (null: the catalogue name). Whether a tool id is known and connected is checked by the service.
    /// </summary>
    public static string? Check(ProjectOption option, JsonNode? value, out JsonNode? normalized, string? tool = null, string? toolName = null)
    {
        normalized = null;
        tool ??= DefaultTool(option);
        var spec = CliTools.CliCatalog.Find(tool);
        switch (option.Kind)
        {
            case OptionKind.Choice:
                var text = ChoiceText(value);
                var choice = option.Choices.FirstOrDefault(c => text is not null && ChoiceText(c.Value) == text);
                if (choice is null)
                {
                    var all = string.Join(", ", option.Choices.Select(c => ChoiceText(c.Value)));
                    return Lang.L($"одно из значений: {all}", $"one of: {all}");
                }

                normalized = choice.Value.DeepClone();
                return null;

            case OptionKind.Number:
                if (value is not JsonValue nv || nv.GetValueKind() != JsonValueKind.Number
                    || !double.TryParse(nv.ToJsonString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var d)
                    || d != Math.Floor(d) || d > int.MaxValue || d < int.MinValue)
                {
                    return Lang.L("нужно целое число", "a whole number is needed");
                }

                if (d < option.Min)
                {
                    return Lang.L($"не меньше {option.Min}", $"at least {option.Min}");
                }

                normalized = (long)d;
                return null;

            case OptionKind.Switch:
                if (value is not JsonValue bv || bv.GetValueKind() is not (JsonValueKind.True or JsonValueKind.False))
                {
                    return Lang.L("нужно включено или выключено", "on or off is needed");
                }

                normalized = bv.GetValue<bool>();
                return null;

            case OptionKind.Text:
                if (Line(option, value, out var line) is { } textError)
                {
                    return textError;
                }

                if (option.Required && line.Length == 0)
                {
                    return Lang.L("не может быть пустым", "cannot be empty");
                }

                if (option.Branch && !BranchName.IsValid(line))
                {
                    return Lang.L("недопустимое имя ветки git", "not a valid git branch name");
                }

                if (option.InnerDir && !DesignStage.IsInnerDir(line))
                {
                    return Lang.L("нужна папка внутри репозитория: путь от его корня, без «..»",
                        "a folder inside the repository is needed: a path from its root, without \"..\"");
                }

                normalized = line;
                return null;

            case OptionKind.List:
                if (value is not JsonArray items)
                {
                    return Lang.L("нужен список строк", "a list of lines is needed");
                }

                var lines = new JsonArray();
                foreach (var item in items)
                {
                    if (Line(option, item, out var l) is { } itemError)
                    {
                        return itemError;
                    }

                    if (l.Length > 0)
                    {
                        lines.Add(l);
                    }
                }

                normalized = lines;
                return null;

            case OptionKind.Effort:
                var effort = value is JsonValue ev && ev.GetValueKind() == JsonValueKind.String ? JsonRead.Str(value).Trim().ToLowerInvariant() : null;
                if (effort is null)
                {
                    return Lang.L("нужна строка", "a string is needed");
                }

                if (effort.Length > 0 && spec?.Efforts is null)
                {
                    var name = toolName ?? spec?.Name ?? tool;
                    return Lang.L($"effort у {name} не настраивается", $"{name} has no effort setting");
                }

                if (effort.Length > 0 && !spec!.Efforts!.Contains(effort))
                {
                    var all = string.Join(", ", spec.Efforts!);
                    return Lang.L($"effort: пусто или одно из {all}", $"effort: empty or one of {all}");
                }

                normalized = effort;
                return null;

            case OptionKind.Tool:
                if (Line(option with { MaxLength = 80 }, value, out var id) is { } toolError)
                {
                    return toolError;
                }

                if (!ToolId().IsMatch(id))
                {
                    return Lang.L("выберите инструмент", "choose a tool");
                }

                normalized = id;
                return null;

            case OptionKind.Folders:
                return AttachedFolders.Check(value, out normalized);

            default:
                if (Line(option with { MaxLength = 200 }, value, out var model) is { } modelError)
                {
                    return modelError;
                }

                if (tool != CliTools.CliCatalog.Claude)
                {
                    normalized = model; // empty: the tool's default; opencode's provider/model is checked by the service
                    return null;
                }

                if (model.Length == 0)
                {
                    if (!option.Required)
                    {
                        normalized = model;
                        return null;
                    }

                    return Lang.L("выберите модель", "choose a model");
                }

                try
                {
                    normalized = Models.CheckModelField(option.Key, model) ?? model;
                    return null;
                }
                catch (AiflowError e)
                {
                    return e.Message;
                }
        }
    }

    /// <summary>A choice compared as text: JSON true and the string "true" are the same choice.</summary>
    private static string? ChoiceText(JsonNode? value) => value is JsonValue v ? v.GetValueKind() switch
    {
        JsonValueKind.String => v.GetValue<string>(),
        JsonValueKind.True => "true",
        JsonValueKind.False => "false",
        _ => null,
    } : null;

    private static string? Line(ProjectOption option, JsonNode? value, out string line)
    {
        line = string.Empty;
        if (value is not JsonValue v || v.GetValueKind() != JsonValueKind.String)
        {
            return Lang.L("нужна строка", "a string is needed");
        }

        line = JsonRead.Str(value).Trim();
        if (line.Contains('\n', StringComparison.Ordinal) || line.Contains('\r', StringComparison.Ordinal))
        {
            return Lang.L("только одна строка", "one line only");
        }

        return line.Length > option.MaxLength
            ? Lang.L($"не длиннее {option.MaxLength} символов", $"at most {option.MaxLength} characters")
            : null;
    }

    // ---------- the window: sections, fields, keys ----------
    private static OptionChoice C(object value, string ru, string en) =>
        new(value is bool b ? JsonValue.Create(b) : JsonValue.Create((string)value), ru, en);

    private static ProjectOption Seg(string key, params OptionChoice[] choices) => new(key, OptionKind.Choice) { Choices = choices };

    private static ProjectOption Num(string key, string unitRu, string unitEn, long min = 0) =>
        new(key, OptionKind.Number) { UnitRu = unitRu, UnitEn = unitEn, Min = min };

    private static ProjectOption Txt(string key, int width, bool mono = false, string phRu = "", string phEn = "") =>
        new(key, OptionKind.Text) { Width = width, Mono = mono, PlaceholderRu = phRu, PlaceholderEn = phEn };

    private static ProjectOption Sw(string key) => new(key, OptionKind.Switch);

    private static ProjectOption Lst(string key, string phRu, string phEn, string emptyRu, string emptyEn) =>
        new(key, OptionKind.List) { Mono = true, Width = 640, PlaceholderRu = phRu, PlaceholderEn = phEn, EmptyRu = emptyRu, EmptyEn = emptyEn };

    private static OptionField F(string labelRu, string labelEn, string hintRu, string hintEn, params ProjectOption[] options) =>
        new(labelRu, labelEn, hintRu, hintEn, options);

    /// <summary>
    /// A role row: its tool, model and effort keys (nested: <c>worker_tool.trivial</c>). A session role needs a model
    /// of Claude Code; the reviewer may leave it to the tool.
    /// </summary>
    private static OptionField Role(string labelRu, string labelEn, string hintRu, string hintEn, string role, string? sub = null,
        bool session = true)
    {
        var tail = sub is null ? string.Empty : "." + sub;
        var toolKey = $"{role}_tool{tail}";
        return F(labelRu, labelEn, hintRu, hintEn,
            new ProjectOption(toolKey, OptionKind.Tool) { Session = session },
            new ProjectOption($"{role}_model{tail}", OptionKind.Model) { ToolKey = toolKey, Required = session },
            new ProjectOption($"{role}_effort{tail}", OptionKind.Effort) { ToolKey = toolKey });
    }

    private static IEnumerable<OptionField> In(string group, params OptionField[] fields) => fields.Select(f => f with { Group = group });

    private static OptionField CacheTtl(string labelRu, string labelEn, string role) =>
        F(labelRu, labelEn,
            "Только для Claude Code: сколько живёт кэш промпта. Запись на 5 минут дешевле, но после паузы дольше весь контекст пишется заново.",
            "Claude Code only: how long the prompt cache lives. A five-minute write is cheaper, but after a longer pause the whole context is written again.",
            Seg(role + "_cache_ttl", C("", "Как решит Claude Code", "As Claude Code decides"), C("5m", "5 минут", "5 minutes"),
                C("1h", "1 час", "1 hour")));

    /// <summary>An id of the CLI registry: a catalogue id or <c>custom-&lt;slug&gt;</c>.</summary>
    [System.Text.RegularExpressions.GeneratedRegex(@"^[a-z0-9][a-z0-9._\-]{0,79}$")]
    private static partial System.Text.RegularExpressions.Regex ToolId();

    private static OptionChoice[] EffortChoices() =>
        [C("", "по умолчанию", "default"), .. Models.Efforts.Select(e => C(e, e, e))];

    private static List<OptionSection> Build() =>
    [
        new("gen", "Общее", "General",
            "Как проект представлен службе и GitHub и сколько задач идёт сразу.",
            "How the project is shown to the service and GitHub, and how many tasks run at once.",
        [
            F("О проекте", "About the project",
                "Одна строка. Её видят планировщики соседних проектов службы, когда решают, куда поставить задачу. Пусто — они видят только имя проекта.",
                "One line. The planners of the other projects of the service see it when they decide where a task goes. Empty: they see only the project name.",
                Txt("description", 640, false, "Например: интернет-магазин — каталог, корзина, оплата", "For example: web shop — catalogue, cart, payment") with { MaxLength = 160 })
                with { ProjectOnly = true },
            F("Базовая ветка", "Base branch",
                "От неё ответвляются ветки задач ai/<id>, в неё мержатся их PR.",
                "Task branches ai/<id> start from it, and their PRs merge into it.",
                Txt("base_branch", 220, true, "master", "master") with { Required = true, MaxLength = 200, Branch = true, LocalOnly = true })
                with { ProjectOnly = true },
            F("Аккаунт GitHub", "GitHub account",
                "Логин GitHub, когда в gh их несколько: PR, ревью и мерж идут от него. Пусто — активный аккаунт gh. Git по SSH он не меняет: remote проекта должен вести на ключ того же аккаунта.",
                "The GitHub login when gh has several: PRs, reviews and merges go from it. Empty: the active gh account. It does not change git over SSH: the project's remote must use a key of the same account.",
                Txt("gh_account", 260, true, "активный аккаунт gh", "the active gh account") with { MaxLength = 39, LocalOnly = true })
                with { ProjectOnly = true },
            F("Разрешения сессий", "Session permissions",
                "auto — безопасные действия одобряет классификатор Claude Code, без вопросов вам; запреты из .claude/settings.json действуют и в нём. acceptEdits — спрашивать о каждой команде вне allow.",
                "auto: the Claude Code classifier approves safe actions without asking you; the denials of .claude/settings.json still apply. acceptEdits: ask about every command outside allow.",
                Seg("permission_mode", C("auto", "auto — решает классификатор", "auto — the classifier decides"),
                    C("acceptEdits", "acceptEdits — спрашивать", "acceptEdits — ask")) with { LocalOnly = true }),
            F("Задач одновременно", "Tasks at once",
                "Столько сессий задач работают сразу. Интерактивная задача и обсуждение, которые ждут вас, слот не занимают. Цели и задачи без цели делят это число поровну.",
                "This many task sessions work at once. An interactive task or a discussion that waits for you takes no slot. Goals and the tasks without a goal share this number equally.",
                Num("concurrency", "задачи", "tasks", 1)),
            F("Закрывать простаивающую сессию", "Close an idle session",
                "Сессия opencode держит свой сервер, пока ждёт следующего сообщения. Через столько минут без хода он закрывается; следующее сообщение открывает сессию снова, с той же беседой.",
                "An opencode session keeps its server while it waits for the next message. After this many minutes without a turn it closes; the next message opens the session again, with the same conversation.",
                Num("session_idle_minutes", "минут", "minutes", 1)),
            F("Показывать проект серверу aiflow", "Show the project to the aiflow server",
                "Нода, вошедшая в сервер aiflow, показывает ему этот проект и берёт его команды.",
                "A node joined to an aiflow server shows it this project and takes its commands.",
                Sw("remote")),
        ]),
        new("folders", "Папки", "Folders",
            "Папки вне репозитория, о которых должны знать сессии задач: макет, данные, спецификации. Сессия получает путь и описание и читает папку сама, когда нужно.",
            "Folders outside the repository that the task sessions should know about: a design, data, specifications. The session gets the path and the description and reads the folder itself when needed.",
        [
            F("Подключённые папки", "Attached folders",
                "Хранится в .aiflow/config.json этого компьютера — в репозиторий не попадает. Содержимое в задание не копируется: только путь, метка и описание; папка передаётся сессии как доступная для чтения. Запись — только если разрешена. Папки нет на диске — задачи идут без неё, на странице проекта она красная. Папки видны на странице проекта под заголовком — щелчок открывает их в проводнике.",
                "Stored in .aiflow/config.json on this computer — it does not reach the repository. The content is not copied into the task: only the path, label and description; the folder is given to the session as readable. Writing only when allowed. A folder missing on the disk: tasks go without it, and the project page shows it in red. The folders are shown under the project heading — a click opens them in the file explorer.",
                new ProjectOption(AttachedFolders.Key, OptionKind.Folders) { LocalOnly = true, NoDefault = true })
                with { ProjectOnly = true },
        ]),
        new("models", "Модели", "Models",
            "Для каждой роли: инструмент, затем модель из доступных в нём, затем effort. Действует на сессии, запущенные после изменения.",
            "For each role: the tool, then a model it offers, then the effort. Applies to sessions started after the change.",
        [
            .. In("planner",
            Role("Планировщик — сложные задачи", "Planner — complex tasks",
                "Каждую задачу сначала получает планировщик: пишет план, поручает исполнителю или делает сам.",
                "Every task goes to the planner first: it writes a plan, hands the task to a worker or does it itself.", "planner", "complex"),
            Role("Планировщик — простые задачи", "Planner — simple tasks",
                "Задачи, которые планировщик оценил как простые.",
                "Tasks the planner assessed as simple.", "planner", "simple"),
            F("Окно контекста планировщика", "Planner context window",
                "Для любого инструмента планировщика. Дойдя до него, сессия сжимает контекст. 0 — как решит сам инструмент (у Claude Code с Sonnet и Opus это ~1 млн). Это только потолок: ход оплачивается по фактическому контексту.",
                "For any planner tool. On reaching it the session compacts its context. 0: as the tool decides (~1M for Claude Code with Sonnet and Opus). It is only a ceiling: a turn costs its actual context.",
                Num("planner_context", "токенов", "tokens")),
            CacheTtl("Срок кэша планировщика", "Planner cache lifetime", "planner")),
            .. In("designer",
            Role("Дизайнер интерфейса", "Interface designer",
                "Этап «дизайн интерфейса» перед планировщиком: только когда вы его попросили и у проекта задан предпросмотр интерфейса.",
                "The stage \"interface design\" before the planner: only when you asked for it and the project has a UI preview.", "designer"),
            F("Окно контекста дизайнера", "Designer context window",
                "Для любого инструмента дизайнера. Дойдя до него, сессия сжимает контекст; 0 — как решит сам инструмент.",
                "For any designer tool. On reaching it the session compacts its context; 0: as the tool decides.",
                Num("designer_context", "токенов", "tokens"))),
            .. In("worker",
            Role("Исполнитель — лёгкие задачи", "Worker — trivial tasks",
                "trivial: механическая правка по точным указаниям, без плана.", "trivial: a mechanical edit by exact instructions, without a plan.", "worker", "trivial"),
            Role("Исполнитель — обычные задачи", "Worker — simple tasks", "simple: обычная задача.", "simple: an ordinary task.", "worker", "simple"),
            Role("Исполнитель — сложные задачи", "Worker — complex tasks",
                "complex: сложная реализация по плану.", "complex: a complex implementation by a plan.", "worker", "complex"),
            F("Effort исполнителя на Opus", "Worker effort on Opus",
                "Когда исполнитель — Claude Code с Opus, этот effort перекрывает effort по сложности.",
                "When the worker is Claude Code with Opus, this effort overrides the effort by complexity.",
                Seg("worker_opus_effort", EffortChoices())),
            F("Окно контекста исполнителя", "Worker context window",
                "Для любого инструмента исполнителя. Дойдя до него, сессия сжимает контекст; 0 — как решит сам инструмент. 220 000: сжатий вдвое меньше, чем при 180 000, а цена почти та же. Выше 260 000 заметно дороже.",
                "For any worker tool. On reaching it the session compacts its context; 0: as the tool decides. 220,000: half as many compactions as at 180,000 at nearly the same price. Above 260,000 it costs notably more.",
                Num("worker_context", "токенов", "tokens")),
            CacheTtl("Срок кэша исполнителя", "Worker cache lifetime", "worker")),
            .. In("reviewer",
            Role("Ревьюер", "Reviewer",
                "Ревьюит PR и, если включена проверка плана, план до вас. Лучше брать модель другого семейства, чем у исполнителя. Применяется со следующего раунда ревью.",
                "Reviews PRs and, when the plan check is on, the plan before you. A model of another family than the worker's is better. Applies from the next review round.",
                "reviewer", session: false),
            CacheTtl("Срок кэша ревьюера", "Reviewer cache lifetime", "reviewer")),
            .. In("talk",
            Role("Обсуждение идеи", "Idea discussion", "Сессия задачи «Обсудить».", "The session of a \"Discuss\" task.", "discuss"),
            Role("Вопрос о коде", "Question about the code", "Сессия задачи «Спросить».", "The session of an \"Ask\" task.", "ask")),
            .. In("coordinator",
            Role("Координатор — чат «Дать задачу»", "Coordinator — the \"Give a task\" chat",
                "Сменили — следующее нажатие «Дать задачу» запустит чат заново.",
                "After a change, the next click on \"Give a task\" starts the chat anew.", "coordinator")),
            .. In("goal",
            Role("Цель", "Goal", "Сессия цели: кругами ставит задачи и решает, что делать дальше.",
                "The goal session: queues tasks in rounds and decides what to do next.", "goal")),
        ])
        {
            Groups =
            [
                new("planner", "Планировщик", "Planner"),
                new("designer", "Дизайнер", "Designer"),
                new("worker", "Исполнитель", "Worker"),
                new("reviewer", "Ревьюер", "Reviewer"),
                new("talk", "Обсуждение и вопросы", "Discussion and questions"),
                new("coordinator", "Координатор", "Coordinator"),
                new("goal", "Цель", "Goal"),
            ],
        },
        new("goals", "Цели", "Goals", "Задачи, которые ведёт их сессия: ставит задачи кругами.",
            "Tasks led by their own session, which queues tasks in rounds.",
        [
            F("Кругов у цели", "Rounds of a goal",
                "Пройдя столько кругов, цель ждёт человека. «Повторить» даёт ещё столько же.",
                "After this many rounds the goal waits for a human. \"Retry\" gives as many again.",
                Num("goal_max_rounds", "кругов", "rounds", 1)),
            F("Планы задач цели одобряет очередь", "The queue approves the plans of goal tasks",
                "Выключено — планы задач цели приходят на одобрение вам, как обычные.",
                "Off: the plans of goal tasks come to you for approval, like any others.",
                Sw("goal_auto_approve") with { LocalOnly = true }),
        ]),
        new("review", "План и ревью", "Plan and review",
            "Проверка плана до вас и ревью PR. Модель ревьюера — в разделе «Модели».",
            "The plan check before you and the PR review. The reviewer model is in \"Models\".",
        [
            F("Проверка плана другой моделью", "Plan check by another model",
                "Замечания ревьюера: ревьюер пишет замечания, планировщик один раз отвечает на них, и план идёт к вам в любом случае.",
                "Reviewer notes: the reviewer writes notes, the planner answers them once, and the plan comes to you in any case.",
                Seg("plan_check", C("advisory", "Замечания ревьюера", "Reviewer notes"), C("off", "Выключена", "Off")) with { LocalOnly = true }),
            F("Сколько раз ревьюер смотрит план", "How many times the reviewer reads a plan", "На одну задачу.", "Per task.",
                Num("plan_check_rounds", "раз", "times", 1)),
            F("Ждать ответа планировщика", "Wait for the planner's answer",
                "Столько ждать ответа на замечания, прежде чем показать план вам.",
                "How long to wait for the answer to the notes before the plan is shown to you.",
                Num("plan_check_wait_minutes", "мин", "min")),
            F("От чьего имени ревью и мерж", "Who reviews and merges",
                "Бот — ревью и мерж от бота с токеном REVIEW_BOT_TOKEN.", "Bot: reviews and merges come from the bot with the REVIEW_BOT_TOKEN token.",
                Seg("review_identity", C("self", "Мой gh", "My gh"), C("bot", "Бот — REVIEW_BOT_TOKEN", "Bot — REVIEW_BOT_TOKEN"))
                    with { LocalOnly = true }),
            F("Раундов ревью", "Review rounds",
                "Столько раундов ревью получает PR, потом он ждёт человека.", "A PR gets this many review rounds, then it waits for a human.",
                Num("max_rounds", "раундов", "rounds", 1)),
            F("Раундов после «Повторить»", "Rounds after \"Retry\"",
                "Сколько раундов ревью даёт «Повторить», когда основные кончились.", "How many review rounds \"Retry\" gives when the main ones ran out.",
                Num("retry_rounds", "раундов", "rounds")),
            F("Раундов, где nit блокирует", "Rounds where a nit blocks",
                "В первых раундах nit блокирует одобрение; дальше PR одобряется, если blocking нет.",
                "In the first rounds a nit blocks the approval; later a PR is approved when nothing is blocking.",
                Num("nit_rounds", "раундов", "rounds") with { LocalOnly = true }),
            F("Сессия ревьюера в следующих раундах", "Reviewer session in later rounds",
                "Продолжать: ревьюер уже прочитал план, дифф и код и смотрит только изменения — минуты вместо десяти. Новая: независимый взгляд, но раунд идёт как первый.",
                "Continue: the reviewer has read the plan, the diff and the code and looks only at the changes, minutes instead of ten. New: a fresh look, but the round takes as long as the first.",
                Seg("reviewer_session", C("continue", "Продолжать прошлую", "Continue the last one"), C("fresh", "Новая каждый раунд", "New every round"))),
            F("Ревьюер молчит", "Reviewer is silent",
                "Ревьюер не присылает событий дольше этого — завис, его останавливают.",
                "A reviewer that sends no events for longer than this is hung and is stopped.",
                Num("reviewer_idle_minutes", "мин", "min", 1)),
            F("Предел одного прогона ревьюера", "Limit of one reviewer run", "Большой PR читается долго.", "A large PR takes long to read.",
                Num("reviewer_timeout_minutes", "мин", "min", 1)),
            F("Запускать ревью без исполнителя", "Start the review without the worker",
                "Ветка PR не отстаёт от базовой — aiflow запускает ревью сам и не будит сессию исполнителя: пробуждение модели стоит загрузки всего её контекста.",
                "When the PR branch is not behind the base, aiflow starts the review itself and does not wake the worker session: waking a model costs loading its whole context.",
                Sw("auto_review")),
            F("Ревью во время CI", "Review during CI",
                "Ревьюер читает PR, пока идёт CI: раунд короче на время сборки. Итог публикуется только при зелёном CI, при красном прогон выброшен и оплачен.",
                "The reviewer reads the PR while CI runs: the round is shorter by the build time. The result is posted only on green CI; on red the run is thrown away, and paid for.",
                Sw("review_during_ci")),
            F("PR на ревью сразу", "PRs in review at once", "Сколько PR ревьюятся одновременно.", "How many PRs are reviewed at the same time.",
                Num("review_concurrency", "PR", "PRs", 1)),
            F("PR с общими файлами", "PRs with shared files",
                "Одновременно: второй после мержа первого вливает базовую ветку, при том же диффе — без повторного ревью. По очереди: второй ждёт, пока первый смержится.",
                "Together: after the first merges, the second merges the base branch in; with the same diff, without another review. In turn: the second waits until the first is merged.",
                Seg("review_shared_files", C("together", "Одновременно", "Together"), C("in_turn", "По очереди", "In turn"))
                    with { LocalOnly = true }),
            F("Предел диффа для ревьюера", "Diff limit for the reviewer",
                "Самый большой дифф PR, который ревьюер получает целиком.", "The largest PR diff the reviewer gets whole.",
                Num("max_diff_chars", "символов", "characters") with { LocalOnly = true }),
        ]),
        new("ci", "CI и мерж", "CI and merge", "Проверки на PR, мерж и что делать, если базовая ветка покраснела.",
            "Checks on PRs, the merge, and what to do when the base branch turns red.",
        [
            F("Проверки CI обязательны", "CI checks are required",
                "Если есть workflow — обязательны, когда в репозитории есть workflow GitHub Actions.",
                "If there is a workflow: required when the repository has a GitHub Actions workflow.",
                Seg("require_ci", C("auto", "Если есть workflow", "If there is a workflow"), C(true, "Всегда", "Always"), C(false, "Нет", "No"))
                    with { LocalOnly = true }),
            F("Ждать появления проверок", "Wait for the checks to appear",
                "GitHub создаёт запуск не сразу, под нагрузкой — через несколько минут после push.",
                "GitHub does not create the run at once; under load, minutes after the push.",
                Num("ci_appear_minutes", "мин", "min") with { LocalOnly = true }),
            F("Ждать окончания CI", "Wait for CI to finish", "Дольше — CI считается зависшим.", "Longer: CI is taken as hung.",
                Num("ci_timeout_minutes", "мин", "min", 1)),
            F("Попыток починить CI", "Attempts to fix CI",
                "Сколько раз подряд ревью возвращает «CI упал», прежде чем звать человека.",
                "How many times in a row the review returns \"CI failed\" before a human is called.",
                Num("max_ci_fixes", "раз", "times")),
            F("Ждать мержа", "Wait for the merge",
                "Одобренный PR не смержился за это время — к человеку, очередь ревью идёт дальше.",
                "An approved PR not merged in this time goes to a human, and the review queue goes on.",
                Num("merge_wait_minutes", "мин", "min")),
            F("Ждать workflow после мержа", "Wait for workflows after the merge",
                "Задачи других проектов, поставленные «после» задачи этого, ждут и workflow на коммите мержа (публикацию пакета). Упали — задача уходит к человеку.",
                "Tasks of other projects queued \"after\" a task of this one also wait for the workflows on the merge commit (a package release). If they fail, the task goes to a human.",
                Sw("wait_workflows") with { LocalOnly = true }),
            F("Следить за базовой веткой", "Watch the base branch",
                "Проверять CI базовой ветки после мержей; покраснела — очередь на паузе, дальше по настройке ниже.",
                "Check the CI of the base branch after merges; when it turns red, the queue pauses, then as set below.",
                Sw("watch_integration") with { LocalOnly = true }),
            F("Базовая ветка покраснела после мержа", "The base branch turned red after a merge",
                "Чинить самому: aiflow перезапускает упавшие задания сборки, а если они падают снова, ставит задачу на починку — она идёт несмотря на паузу.",
                "Fix it myself: aiflow reruns the failed build jobs, and if they fail again, queues a fix task, which runs despite the pause.",
                Seg("base_fix", C("auto", "Чинить самому", "Fix it myself"), C("ask", "Спросить меня", "Ask me"), C("off", "Только пауза", "Pause only"))),
            F("Перезапусков до задачи на починку", "Reruns before a fix task", "0 — сразу задача.", "0: a task at once.",
                Num("base_fix_reruns", "раз", "times")),
            F("Перезапуск при сбое раннера", "Rerun after a runner failure",
                "Сборка базовой ветки упала из-за раннера, а не кода — столько минут между перезапусками. Не меньше 5.",
                "When the base branch build failed because of the runner, not the code: this many minutes between reruns. At least 5.",
                Num("base_infra_rerun_minutes", "мин", "min", 5)),
            F("Команды после мержа", "Commands after the merge",
                "Выполняются по очереди в папке проекта, в фоне, по одной задаче за раз. Например, выкатить смерженное на свою машину. В окружении — AIFLOW_TASK, AIFLOW_PR, AIFLOW_BASE.",
                "Run in turn in the project folder, in the background, one task at a time. For example, deploy the merged code to your machine. The environment has AIFLOW_TASK, AIFLOW_PR, AIFLOW_BASE.",
                Lst("after_merge", "например: docker compose up -d --build", "for example: docker compose up -d --build", "Команд нет.", "No commands.")
                    with { LocalOnly = true }),
            F("Метки PR", "PR labels", "Метки GitHub, которыми aiflow отмечает состояние PR.", "The GitHub labels aiflow marks the state of a PR with.",
                Txt("labels.approved", 170, true) with { CapRu = "план одобрен", CapEn = "plan approved", Required = true, MaxLength = 50, LocalOnly = true },
                Txt("labels.needs_human", 170, true) with { CapRu = "нужен человек", CapEn = "needs a human", Required = true, MaxLength = 50, LocalOnly = true },
                Txt("labels.retry", 170, true) with { CapRu = "повторить", CapEn = "retry", Required = true, MaxLength = 50, LocalOnly = true }),
        ]),
        new("sessions", "Сессии задач", "Task sessions", "Как сессии ищут по коду, запускают тесты и что делать с зависшими.",
            "How sessions search the code and run tests, and what to do with hung ones.",
        [
            F("Поиск по коду", "Code search",
                "Как принято в проекте — агенты из .claude/agents и CLAUDE.md; aiflow перестаёт подсказывать своего агента поиска.",
                "As the project does it: the agents of .claude/agents and CLAUDE.md; aiflow stops suggesting its own search agent.",
                Seg("explorer", C("aiflow", "Агент плагина — aiflow:explorer", "The plugin's agent — aiflow:explorer"),
                    C("project", "Как принято в проекте", "As the project does it"))),
            F("Поиск символа текстом", "Text search for a symbol",
                "Сессия ищет класс или метод через grep, rg или Grep по дереву кода. Напоминать — к выводу добавляется подсказка искать через LSP или сабагент; отклонять — команда не выполняется. Строки, логи и названные файлы не затронуты.",
                "A session searches for a class or a method with grep, rg or Grep over the code tree. Remind: the output gets a hint to use LSP or a subagent; refuse: the command does not run. Strings, logs and named files are not affected.",
                Seg("search_guard", C("note", "Напоминать", "Remind"), C("deny", "Отклонять", "Refuse"), C("off", "Не следить", "Do not watch"))),
            F("Команда тестов", "Test command",
                "На место {args} сессия ставит то, что дала бы раннеру тестов. Когда команда задана, прямой dotnet test, pytest, npm test aiflow отклоняет. Пусто — тесты как обычно.",
                "A session puts what it would give the test runner in place of {args}. When the command is set, aiflow refuses a direct dotnet test, pytest or npm test. Empty: tests as usual.",
                Txt("test_command", 760, true, "например: docker run --rm -v …:/src:ro project-tests {args}", "for example: docker run --rm -v …:/src:ro project-tests {args}")
                    with { LocalOnly = true })
                with { ProjectOnly = true },
            F("Команда dev-сервера", "Dev server command",
                "Для aiflow serve без команды; {port} заменяется свободным портом. Пусто — команду называет сессия.",
                "For aiflow serve without a command; {port} becomes a free port. Empty: the session names the command.",
                Txt("dev_server", 520, true, "npm run dev -- --port {port} --strictPort", "npm run dev -- --port {port} --strictPort") with { LocalOnly = true })
                with { ProjectOnly = true },
            F("Предпросмотр интерфейса", "UI preview",
                "Команда, которая показывает компоненты в браузере, например Storybook; {port} заменяется свободным портом. С ней доступен этап «дизайн интерфейса» перед планировщиком. Пусто — этапа нет.",
                "The command that shows the components in the browser, for example Storybook; {port} becomes a free port. It makes the stage \"interface design\" before the planner available. Empty: no such stage.",
                Txt("ui_preview.command", 520, true, "npm run storybook -- --port {port} --exact-port", "npm run storybook -- --port {port} --exact-port") with { LocalOnly = true })
                with { ProjectOnly = true },
            F("Папка предпросмотра", "UI preview folder",
                "Где запускать команду предпросмотра: путь от корня репозитория. Пусто — корень.",
                "Where the preview command runs: a path from the repository root. Empty: the root.",
                Txt("ui_preview.dir", 320, true, "например: web", "for example: web") with { LocalOnly = true, InnerDir = true })
                with { ProjectOnly = true },
            F("Указания дизайнеру", "Notes for the designer",
                "Одна строка в задание дизайнеру: где лежат компоненты и их истории, чем пользоваться.",
                "One line for the designer: where the components and their stories are, what to use.",
                Txt("ui_preview.notes", 640, false, "например: компоненты в web/src/ui, истории рядом с ними", "for example: components are in web/src/ui, their stories beside them") with { LocalOnly = true })
                with { ProjectOnly = true },
            F("Подготовка рабочей копии", "Worktree setup",
                "Выполняются по очереди в новой копии задачи, в фоне, сразу после старта первой сессии. Без них LSP в копии отвечает неполно, а первая сборка начинается с восстановления.",
                "Run in turn in the new worktree of a task, in the background, right after the first session starts. Without them LSP answers incompletely in the worktree, and the first build starts with a restore.",
                Lst("worktree_setup", "например: dotnet restore", "for example: dotnet restore", "Команд нет — свежая копия без пакетов.",
                    "No commands: a fresh worktree has no packages.") with { LocalOnly = true }),
            F("Фоновая команда зависла", "A background command hung",
                "Сессия ждёт фоновую команду, а та столько минут молчит — сессию останавливают и продолжают с объяснением. 0 — не следить.",
                "When a session waits for a background command that is silent this many minutes, the session is stopped and resumed with an explanation. 0: do not watch.",
                Num("background_idle_minutes", "мин", "min")),
            F("Возобновлять сессию сам", "Resume a session automatically",
                "Сколько раз подряд монитор сам возобновляет остановленную или пропавшую сессию. 0 — никогда.",
                "How many times in a row the monitor resumes a stopped or lost session itself. 0: never.",
                Num("auto_resume", "раз подряд", "times in a row")),
            F("Пауза при исчерпанном лимите", "Pause when a limit is used up",
                "Когда время сброса лимита не прочитать, очередь стоит столько.", "When the reset time of the limit cannot be read, the queue waits this long.",
                Num("rate_limit_pause_minutes", "мин", "min", 1)),
            F("Закрывать отвеченный вопрос", "Close an answered question",
                "Вопрос с ответом без продолжения закрывается сам через столько часов.", "An answered question with no follow-up closes itself after this many hours.",
                Num("answered_ttl_hours", "ч", "h")),
        ]),
        new("paths", "Защищённые пути", "Protected paths", "Шаблоны glob от корня репозитория.", "Glob patterns from the repository root.",
        [
            F("Только человек, и в режиме цели", "Only a person, also for a goal",
                "Задаче цели aiflow сам разрешает защищённый путь, который ей нужен: ночью спросить некого. Эти пути он не разрешает никогда. «**» — не разрешать ничего.",
                "A task of a goal gets the protected path it needs from aiflow itself: at night there is nobody to ask. These paths it never allows. \"**\": allow nothing.",
                Lst("goal_keep_paths", "например: src/Server/Auth/**", "for example: src/Server/Auth/**",
                    "Задаче цели aiflow разрешит любой путь.", "aiflow allows a task of a goal any path.") with { LocalOnly = true }),
            F("Защищённые пути", "Protected paths",
                "PR, который меняет эти пути, aiflow не мержит сам — он ждёт человека. «**/auth/**» здесь нет намеренно: он задевает и экран входа во фронтенде; серверную аутентификацию защищайте путём проекта.",
                "A PR that changes these paths is not merged by aiflow itself: it waits for a human. \"**/auth/**\" is left out on purpose: it also hits the sign-in screen of a frontend; protect server authentication with a path of the project.",
                Lst("protected_paths", "например: src/Server/Auth/**", "for example: src/Server/Auth/**", "Защищённых путей нет.", "No protected paths.")
                    with { LocalOnly = true }),
        ]),
        new("notify", "Уведомления", "Notifications", "Кого и о чём будит очередь.", "Whom the queue wakes, and about what.",
        [
            F("Что монитор пишет оркестратору", "What the monitor tells the orchestrator",
                "Каждая строка будит модель оркестратора. Только ответы — ответы на ваши вопросы о коде.",
                "Every line wakes the orchestrator model. Answers only: the answers to your questions about the code.",
                Seg("notify", C("answers", "Только ответы", "Answers only"), C("important", "Всё, что ждёт вас", "All that waits for you"),
                    C("all", "Все события", "All events"), C("none", "Ничего", "Nothing"))),
            F("Системные уведомления", "System notifications",
                "О том, что ждёт вас: план готов, нужен ответ, смержено. Со звуком — только когда ждут вашего решения. От настройки выше не зависят.",
                "About what waits for you: a plan is ready, an answer is needed, merged. With a sound only when your decision is awaited. They do not depend on the setting above.",
                Sw("desktop_notify")),
        ]),
        new("keep", "Хранение", "Retention", "Когда удалять то, что осталось от законченных задач.", "When to delete what is left of finished tasks.",
        [
            F("Рабочая копия законченной задачи", "Worktree of a finished task",
                "Сборка и пакеты занимают гигабайты. Ветка ai/<id> остаётся, незакоммиченное уходит в git stash. -1 — не удалять.",
                "Builds and packages take gigabytes. The ai/<id> branch stays, uncommitted changes go to git stash. -1: do not delete.",
                Num("worktree_keep_hours", "ч", "h", -1)),
            F("Сессии законченной задачи", "Sessions of a finished task",
                "Столько дней их можно читать и продолжать. 0 — не удалять.", "They can be read and resumed this many days. 0: do not delete.",
                Num("session_keep_days", "дн.", "days")),
            F("Приложенные файлы", "Attached files",
                "Файлы из «Добавить файлы» и aiflow attach. 0 — не удалять.", "Files from \"Add files\" and aiflow attach. 0: do not delete.",
                Num("files_keep_days", "дн.", "days")),
        ]),
    ];
}
