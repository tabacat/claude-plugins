using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Aiflow.Core;
using Aiflow.Core.CliTools;
using Aiflow.Service.Harness;
using static Aiflow.Core.Lang;

namespace Aiflow.Service.CliTools;

/// <summary>
/// What one probe of a CLI found: where it is, its version, the login check (null: not checked), an error, and
/// <paramref name="NoEffort"/>: the installed CLI does not take the effort levels of its catalogue entry (an OpenCode
/// whose <c>opencode run --help</c> does not name <c>--variant</c>).
/// </summary>
public sealed record CliProbe(string? Path, string? Version, bool? SignedIn, string? Error, bool NoEffort = false);

/// <summary>
/// Finds the agent CLIs of the machine for the «Tools» card: a PATH lookup, then the version and the login probes of
/// the catalogue, each at most <see cref="ProbeTimeout"/> seconds, every CLI at the same time. What was found, the models
/// included, stays <see cref="CacheFor"/>, or until that CLI is checked or its models are asked for again. A CLI that is not installed is
/// <see cref="CliStates.Missing"/>, not an error. Programs, the clock and the platform come from the seams.
/// </summary>
public sealed partial class CliDetector(ServiceSeams seams)
{
    /// <summary>The longest wait for one probe, in seconds.</summary>
    public const int ProbeTimeout = 10;

    /// <summary>How long a detection stays.</summary>
    public static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(60);

    /// <summary>The CLIs of the catalogue with an aiflow plugin, and the name of their harness.</summary>
    public static readonly IReadOnlyDictionary<string, string> PluginHarness = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        [CliCatalog.Claude] = "claude-code",
        [CliCatalog.Codex] = CliCatalog.Codex,
        [CliCatalog.Qwen] = CliCatalog.Qwen,
        [CliCatalog.Opencode] = CliCatalog.Opencode,
    };

    private const int MaxModels = 500;

    private readonly object _gate = new();
    private readonly Dictionary<string, (CliProbe Probe, DateTimeOffset At)> _probes = new(StringComparer.Ordinal);
    private readonly Dictionary<string, ModelList> _models = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (PluginEntry? Entry, DateTimeOffset At)> _plugins = new(StringComparer.Ordinal);

    /// <summary>
    /// <c>get_tools</c>: <c>{tools: [...], setup_done}</c>. <paramref name="refresh"/> probes every CLI again;
    /// <paramref name="only"/> probes that one again (with its models).
    /// </summary>
    public JsonObject Tools(bool refresh = false, string? only = null)
    {
        var config = GlobalSettings.ReadTools();
        var customs = CliToolConfig.Customs(config);
        lock (_gate)
        {
            var now = seams.Clock.GetUtcNow();
            if (only is not null)
            {
                _probes.Remove(only);
                _models.Remove(only);
                _plugins.Remove(only);
            }

            var stale = new List<Action>();
            foreach (var spec in CliCatalog.All)
            {
                if (refresh || !_probes.TryGetValue(spec.Id, out var p) || now - p.At >= CacheFor)
                {
                    _models.Remove(spec.Id);
                    stale.Add(() => Keep(spec.Id, Probe(spec)));
                }
            }

            foreach (var cli in customs)
            {
                if (refresh || !_probes.TryGetValue(cli.Id, out var p) || now - p.At >= CacheFor)
                {
                    _models.Remove(cli.Id);
                    stale.Add(() => Keep(cli.Id, new CliProbe(LocateCustom(cli.Run), null, null, null)));
                }
            }

            // the plugin of every CLI with a plugin harness, as that harness reads it, when the CLI is found
            var harnesses = new Harnesses(Harness());
            foreach (var (id, name) in PluginHarness)
            {
                if (refresh || !_plugins.TryGetValue(id, out var plugin) || now - plugin.At >= CacheFor)
                {
                    stale.Add(() =>
                    {
                        var entry = Locate(CliCatalog.Find(id)!) is null ? null : harnesses.Get(name).InstalledPlugin();
                        lock (_probes)
                        {
                            _plugins[id] = (entry, seams.Clock.GetUtcNow());
                        }
                    });
                }
            }

            RunAll(stale);

            // the models of what was found and has none yet: a second round, after the versions
            var lists = new List<Action>();
            foreach (var spec in CliCatalog.All.Where(Unlisted))
            {
                lists.Add(() => ReadModels(spec));
            }

            foreach (var cli in customs.Where(c => c.Models is not null && !_models.ContainsKey(c.Id)))
            {
                if (_probes[cli.Id].Probe.Path is not null)
                {
                    lists.Add(() => StoreModels(cli.Id, CustomModels(cli.Models!)));
                }
            }

            RunAll(lists);
            var items = new JsonArray();
            foreach (var spec in CliCatalog.All)
            {
                items.Add(Item(spec, config));
            }

            foreach (var cli in customs)
            {
                items.Add(Item(cli));
            }

            return new JsonObject { ["tools"] = items, ["setup_done"] = GlobalSettings.ToolsSetupDone() };
        }
    }

    /// <summary>
    /// The row of <see cref="Tools"/> of one CLI of the catalogue (the chat of a session needs only its own). A kept
    /// detection younger than <see cref="CacheFor"/> is used as it is, else only this CLI is probed: what was found about
    /// the others, and its age, stays. <paramref name="models"/> false: its models are not asked for.
    /// </summary>
    public JsonObject Row(CliToolSpec spec, bool models)
    {
        var config = GlobalSettings.ReadTools();
        lock (_gate)
        {
            if (!_probes.TryGetValue(spec.Id, out var p) || seams.Clock.GetUtcNow() - p.At >= CacheFor)
            {
                _models.Remove(spec.Id);
                Keep(spec.Id, Probe(spec));
            }

            if (models && Unlisted(spec))
            {
                ReadModels(spec);
            }

            return Item(spec, config);
        }
    }

    /// <summary>
    /// The CLIs of the catalogue on which a session can start now: enabled, installed, signed in. Only those with an old
    /// detection are probed, all at the same time; nothing asks for their models.
    /// </summary>
    public IReadOnlyList<CliToolSpec> Ready()
    {
        var config = GlobalSettings.ReadTools();
        lock (_gate)
        {
            var now = seams.Clock.GetUtcNow();
            var specs = CliCatalog.All.Where(s => s.Session).ToList();
            var stale = specs.Where(s => !_probes.TryGetValue(s.Id, out var p) || now - p.At >= CacheFor).ToList();
            stale.ForEach(s => _models.Remove(s.Id));
            RunAll([.. stale.Select(s => (Action)(() => Keep(s.Id, Probe(s))))]);
            return [.. specs.Where(s => JsonRead.AsString(Item(s, config)["state"]) == CliStates.Ok)];
        }
    }

    // the CLI was found, but its models were not asked for yet
    private bool Unlisted(CliToolSpec spec) =>
        spec.ModelsArgs is not null && !_models.ContainsKey(spec.Id) && _probes[spec.Id].Probe is { Path: not null, Error: null };

    private void ReadModels(CliToolSpec spec) => StoreModels(spec.Id, Models([_probes[spec.Id].Probe.Path!, .. spec.ModelsArgs!]));

    /// <summary>
    /// The CLIs as the last detection left them, without a probe: the rows of <see cref="Tools"/> cut to what a role row
    /// of the settings window needs (<c>id, name, state, why, models, models_at, models_error, efforts, session, reviews</c>).
    /// Empty when a CLI was never probed, its detection is older than <see cref="CacheFor"/>, its models were not asked
    /// for or a detection runs right now: the window then asks <c>get_tools</c> itself.
    /// </summary>
    public JsonArray Cached() => Last() is { Old: false } last ? last.Rows : [];

    /// <summary>
    /// <see cref="Cached"/> with the rows of an old detection too (<c>Old</c>). It never waits: the probes of a detection
    /// that runs take many seconds.
    /// </summary>
    public (JsonArray Rows, bool Old) Last()
    {
        var config = GlobalSettings.ReadTools();
        var customs = CliToolConfig.Customs(config);
        if (!Monitor.TryEnter(_gate))
        {
            return ([], true);
        }

        try
        {
            var ids = CliCatalog.All.Select(s => s.Id).Concat(customs.Select(c => c.Id)).ToList();
            if (ids.Any(id => !_probes.ContainsKey(id)) || CliCatalog.All.Any(Unlisted))
            {
                return ([], true);
            }

            var now = seams.Clock.GetUtcNow();
            var rows = CliCatalog.All.Select(s => Item(s, config)).Concat(customs.Select(Item));
            string[] keep = ["id", "name", "state", "why", "models", "models_at", "models_error", "efforts", "session", "reviews"];
            return (new JsonArray([.. rows.Select(r => (JsonNode?)new JsonObject(keep.Select(k =>
                KeyValuePair.Create(k, r[k]?.DeepClone()))))]), ids.Any(id => now - _probes[id].At >= CacheFor));
        }
        finally
        {
            Monitor.Exit(_gate);
        }
    }

    /// <summary>Why a CLI cannot be chosen for a role, by its state; empty when it can (<see cref="CliStates.Ok"/>).</summary>
    public static string Why(string state) => state switch
    {
        CliStates.Login => L("нужен вход", "sign-in needed"),
        CliStates.Missing => L("не установлен", "not installed"),
        CliStates.Error => L("ошибка запуска", "start error"),
        CliStates.Off => L("отключён", "disabled"),
        _ => string.Empty,
    };

    /// <summary>The models of <paramref name="id"/> again; → the error text, or null.</summary>
    public string? RefreshModels(string id)
    {
        lock (_gate)
        {
            _models.Remove(id);
        }

        var tools = Tools();
        var item = (tools["tools"] as JsonArray)?.OfType<JsonObject>().FirstOrDefault(t => JsonRead.AsString(t["id"]) == id);
        return item is null ? L("такого CLI нет", "there is no such CLI") : JsonRead.AsString(item["models_error"]);
    }

    /// <summary>Forgets what was found about <paramref name="id"/> (a removed or a newly added CLI).</summary>
    public void Forget(string id)
    {
        lock (_gate)
        {
            _probes.Remove(id);
            _models.Remove(id);
        }
    }

    /// <summary>The program of a run command of an added CLI (its first word): an existing file, or found on PATH; else null.</summary>
    public string? LocateCustom(string run)
    {
        var words = CliToolConfig.Words(run);
        if (words.Count == 0 || words[0].Length == 0)
        {
            return null;
        }

        return Path.IsPathRooted(words[0]) ? (File.Exists(words[0]) ? words[0] : null) : seams.Which(words[0]);
    }

    /// <summary>The models of a models command of an added CLI; the error says why there are none.</summary>
    public ModelList CustomModels(string command)
    {
        var words = CliToolConfig.Words(command);
        if (words.Count == 0 || LocateCustom(command) is not { } program)
        {
            return new ModelList([], null, L($"программа {(words.Count > 0 ? words[0] : command)} не найдена",
                $"the program {(words.Count > 0 ? words[0] : command)} is not found"));
        }

        return Models([program, .. words.Skip(1)]);
    }

    /// <summary>The command that signs in to <paramref name="spec"/> in a terminal; null when it is not found.</summary>
    public IReadOnlyList<string>? LoginCommand(CliToolSpec spec) =>
        Locate(spec) is { } path ? [path, .. spec.LoginCommand] : null;

    // where a CLI of the catalogue is: OpenCode as aiflow runs it (the seam), the others on PATH
    private string? Locate(CliToolSpec spec) =>
        spec.Id == CliCatalog.Opencode ? seams.OpencodeExe() : spec.Exes.Select(seams.Which).FirstOrDefault(p => p is not null);

    private HarnessEnv Harness() => seams.PanelHarnessEnv with { Run = seams.Run, Which = seams.Which };

    private void Keep(string id, CliProbe probe)
    {
        lock (_probes)
        {
            _probes[id] = (probe, seams.Clock.GetUtcNow());
        }
    }

    private void StoreModels(string id, ModelList list)
    {
        lock (_probes)
        {
            _models[id] = list;
        }
    }

    // every probe on its own thread: the slowest one sets the wait, not their sum
    private static void RunAll(List<Action> work)
    {
        if (work.Count == 0)
        {
            return;
        }

        var tasks = work.Select(w => Task.Factory.StartNew(w, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default))
            .ToArray();
        Task.WaitAll(tasks);
    }

    /// <summary>The probe of one CLI of the catalogue: found, the version, then the login check.</summary>
    public CliProbe Probe(CliToolSpec spec)
    {
        if (Locate(spec) is not { } path)
        {
            return new CliProbe(null, null, null, null);
        }

        var exe = spec.Exes[0];
        var (version, error) = Call([path, .. spec.VersionArgs], $"{exe} {string.Join(' ', spec.VersionArgs)}");
        if (error is not null)
        {
            return new CliProbe(path, null, null, error);
        }

        bool? signedIn = null;
        if (spec.LoginArgs is { } login)
        {
            var (_, loginError) = Call([path, .. login], $"{exe} {string.Join(' ', login)}");
            signedIn = loginError is null;
        }

        // an older opencode has no --variant: its row then has no effort levels (the save check and the reviewer follow)
        var noEffort = false;
        if (spec.Id == CliCatalog.Opencode && spec.Efforts is not null)
        {
            var (help, helpError) = Call([path, "run", "--help"], $"{exe} run --help");
            noEffort = helpError is not null || !Opencode.HelpNamesVariant(help);
            Opencode.RememberVariant(path, !noEffort); // the reviewer of this process reads the same answer
        }

        return new CliProbe(path, VersionOf(version), signedIn, null, noEffort);
    }

    // one probe: its output, or why it failed (did not start, did not answer in time, a non-zero exit)
    private (string Output, string? Error) Call(IReadOnlyList<string> cmd, string shown)
    {
        try
        {
            var r = seams.Run(cmd, null, ProbeTimeout, null);
            if (r.ExitCode == 0)
            {
                return (r.Stdout, null);
            }

            var text = FirstLine(r.Stderr.Trim().Length > 0 ? r.Stderr : r.Stdout);
            return (string.Empty, $"{shown}: exit {r.ExitCode}" + (text.Length > 0 ? ": " + text : string.Empty));
        }
        catch (RunTimeoutException)
        {
            return (string.Empty, L($"{shown} не ответил за {ProbeTimeout} с. Проверьте, что он запускается из терминала, и нажмите «Повторить».",
                $"{shown} did not answer in {ProbeTimeout} s. Check that it starts from a terminal and press “Retry”."));
        }
        catch (Exception e) when (e is IOException or System.ComponentModel.Win32Exception or InvalidOperationException
            or UnauthorizedAccessException or AiflowError)
        {
            return (string.Empty, L($"{shown} не запустился: {e.Message}", $"{shown} did not start: {e.Message}"));
        }
    }

    private ModelList Models(IReadOnlyList<string> cmd)
    {
        var (output, error) = Call(cmd, string.Join(' ', cmd.Skip(1).Prepend(Path.GetFileNameWithoutExtension(cmd[0]))));
        var at = Time.Iso(seams.Clock);
        if (error is not null)
        {
            return new ModelList([], at, error);
        }

        var models = output.Split('\n').Select(l => l.Trim())
            .Where(l => l.Length is > 0 and <= 200 && !l.Any(char.IsWhiteSpace))
            .Distinct(StringComparer.Ordinal).Take(MaxModels).ToList();
        return new ModelList(models, at, null);
    }

    private JsonObject Item(CliToolSpec spec, JsonObject config)
    {
        var probe = _probes[spec.Id].Probe;
        var found = probe.Path is not null;
        var enabled = CliToolConfig.IsEnabled(config, spec, found);
        var state = !found ? CliStates.Missing
            : !enabled ? CliStates.Off
            : probe.Error is not null ? CliStates.Error
            : probe.SignedIn == false ? CliStates.Login
            : CliStates.Ok;
        var models = spec.ModelsArgs is null ? new ModelList(spec.FixedModels, null, null)
            : _models.TryGetValue(spec.Id, out var list) ? list : new ModelList([], null, null);
        JsonNode? plugin = null;
        if (found && _plugins.TryGetValue(spec.Id, out var p) && p.Entry is { } entry)
        {
            plugin = new JsonObject { ["installed"] = entry.Installed, ["version"] = entry.Version, ["latest"] = entry.Latest };
        }

        return new JsonObject
        {
            ["id"] = spec.Id,
            ["name"] = spec.Name,
            ["abbr"] = spec.Abbr,
            ["custom"] = false,
            ["enabled"] = enabled,
            ["state"] = state,
            ["why"] = Why(state),
            ["version"] = probe.Version,
            ["path"] = probe.Path,
            ["login"] = found ? LoginText(spec, probe) : null,
            ["install"] = spec.InstallFor(seams.Platform),
            ["error"] = probe.Error,
            ["models"] = new JsonArray([.. models.Items.Select(m => (JsonNode?)m)]),
            ["models_at"] = models.At,
            ["models_error"] = models.Error,
            ["plugin"] = plugin,
            ["efforts"] = spec.Efforts is { } efforts && !probe.NoEffort ? new JsonArray([.. efforts.Select(e => (JsonNode?)e)]) : null,
            ["session"] = spec.Session,
            ["reviews"] = spec.Reviews,
            ["used_by"] = new JsonArray(), // the panel fills it from the configs of the projects (ToolUsage)
        };
    }

    private JsonObject Item(CustomCli cli)
    {
        var probe = _probes[cli.Id].Probe;
        var models = cli.Models is null ? new ModelList([], null, null)
            : _models.TryGetValue(cli.Id, out var list) ? list : new ModelList([], null, null);
        var state = probe.Path is null ? CliStates.Missing : !cli.Enabled ? CliStates.Off : CliStates.Ok;
        return new JsonObject
        {
            ["id"] = cli.Id,
            ["name"] = cli.Name,
            ["abbr"] = Abbr(cli.Name),
            ["custom"] = true,
            ["enabled"] = cli.Enabled,
            ["state"] = state,
            ["why"] = Why(state),
            ["version"] = null,
            ["path"] = probe.Path,
            ["login"] = null,
            ["install"] = null,
            ["error"] = null,
            ["run"] = cli.Run,
            ["models_command"] = cli.Models,
            ["models"] = new JsonArray([.. models.Items.Select(m => (JsonNode?)m)]),
            ["models_at"] = models.At,
            ["models_error"] = models.Error,
            ["plugin"] = null,
            ["efforts"] = null,
            ["session"] = cli.Session,
            ["resume"] = cli.Resume,
            ["reviews"] = true,
            ["used_by"] = new JsonArray(),
        };
    }

    // the login line: the check of the catalogue, the opencode Go key, or "not checked"
    private static string LoginText(CliToolSpec spec, CliProbe probe)
    {
        if (spec.Id == CliCatalog.Opencode)
        {
            return GlobalSettings.KeySet() ? L("ключ opencode Go", "opencode Go key") : L("без ключа opencode Go", "no opencode Go key");
        }

        return probe.SignedIn switch
        {
            true => L("выполнен", "signed in"),
            false => L("нужен вход", "sign-in needed"),
            null => L("не проверяется", "not checked"),
        };
    }

    /// <summary>The two letters of the icon of an added CLI: the first letters of two words, or the first two letters.</summary>
    public static string Abbr(string name)
    {
        var words = name.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        var abbr = words.Length >= 2 ? $"{words[0][0]}{words[1][0]}" : name.Trim().Length >= 2 ? name.Trim()[..2] : name.Trim();
        return abbr.ToUpperInvariant();
    }

    /// <summary>The version in the output of a version probe: the first dotted number, else the first line (cut).</summary>
    public static string? VersionOf(string output)
    {
        var match = VersionRegex().Match(output);
        if (match.Success)
        {
            return match.Value;
        }

        var line = FirstLine(output);
        return line.Length == 0 ? null : line.Length > 40 ? line[..40] : line;
    }

    private static string FirstLine(string text)
    {
        var line = text.Trim().Split('\n')[0].Trim();
        return line.Length > 300 ? line[..300] : line;
    }

    [GeneratedRegex(@"\d+(?:\.\d+)+(?:-[0-9A-Za-z.]+)?")]
    private static partial Regex VersionRegex();
}

/// <summary>The models of a CLI: the list, when it was read (null: a fixed list) and why there is none.</summary>
public sealed record ModelList(IReadOnlyList<string> Items, string? At, string? Error);
