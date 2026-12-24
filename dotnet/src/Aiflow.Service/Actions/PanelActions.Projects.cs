using System.Text.Json.Nodes;
using Aiflow.Core;
using static Aiflow.Core.Lang;
using static Aiflow.Service.Actions.ActionReplies;

namespace Aiflow.Service.Actions;

/// <summary>The projects of the panel: their groups, their folders, a new project and one that goes.</summary>
public sealed partial class PanelActions
{
    /// <summary>
    /// <c>project_groups</c> <c>{op, ...}</c>: the groups of projects of the machine (<see cref="ProjectGroups"/>);
    /// → <c>{ok, project_groups}</c> with the groups of the projects this panel serves. A bad request is 400, nothing written.
    /// </summary>
    private (int, JsonObject) ProjectGroupsAction(JsonObject body)
    {
        bool Known(string key) => _c.Projects.TryGetStore(key, out _);
        var result = GlobalSettings.ChangeGroups(groups => ProjectGroups.Apply(groups, body, Known));
        return result.Groups is { } list
            ? Ok(new JsonObject { ["project_groups"] = ProjectGroups.ToJson(ProjectGroups.Visible(list, Known)) })
            : Error(400, result.Error ?? string.Empty);
    }

    // only the root of the project from the registry: no path is taken from the request
    private (int, JsonObject) OpenFolder(Store store) =>
        _c.Opener.OpenFolder(store.Root) ? Ok() : Error(400, L("папку проекта не открыть", "cannot open the project folder"));

    /// <summary>
    /// <c>open_attached_folder</c> <c>{value: path}</c>: opens a folder attached to the project. Only a path from the
    /// project's <c>folders</c> is opened, and only when it is on disk.
    /// </summary>
    private (int, JsonObject) OpenAttachedFolder(Store store, JsonObject body)
    {
        if (AttachedFolders.Find(store.Config(), Value(body)) is not { } folder)
        {
            return Error(400, L("папка не подключена к проекту", "the folder is not attached to the project"));
        }

        if (!Directory.Exists(folder.Path))
        {
            return Error(400, L("папки нет на диске", "the folder is not on disk"));
        }

        return _c.Opener.OpenFolder(folder.Path) ? Ok() : Error(400, L("папку не открыть", "cannot open the folder"));
    }

    private (int, JsonObject) Forget(Store store)
    {
        if (!_c.Service)
        {
            return Error(400, L("проекты убираются только из общей панели службы", "projects are removed only from the service panel"));
        }

        _c.Forget(store.Root);
        return Ok();
    }

    // a root that the panel already serves
    private bool Registered(string root) => _c.Projects.TryGetStore(PanelLinks.ProjectKey(root), out _);

    /// <summary><c>probe_project</c>: what the "Add project" dialog knows about a folder (see <see cref="ProjectSetup.Probe"/>).</summary>
    // git of the probe is the real one: it only reads the repository, and the seam of the programs stands for the model lists in tests.
    private (int, JsonObject) ProbeProject(JsonObject body) => (200, ProjectSetup.Probe(Value(body), ProcessRunner.Default, Registered));

    /// <summary>
    /// <c>add_project</c>: the folder of a git repository joins the service. A repository without aiflow gets the steps of
    /// <c>aiflow init</c> with the chosen base branch and limits; one with aiflow gets only what differs. The registry
    /// takes the project only after the setup went through.
    /// </summary>
    private (int, JsonObject) AddProject(JsonObject body)
    {
        if (_c.Register is not { } register)
        {
            return Error(400, L("проекты добавляются только в общей панели службы", "projects are added only in the service panel"));
        }

        var form = AiflowJson.Parse(Value(body)) as JsonObject
            ?? throw new ArgumentException(L("нет данных проекта", "no project data"));
        var probe = ProjectSetup.Probe(JsonRead.Str(JsonRead.Or(form["path"], string.Empty)), ProcessRunner.Default, Registered);
        if (probe["exists"]?.GetValue<bool>() != true)
        {
            return Error(400, L("папка не найдена", "the folder is not found"));
        }

        if (probe["git"]?.GetValue<bool>() != true)
        {
            return Error(400, L("в папке нет git-репозитория — выберите корень репозитория или выполните git init",
                "the folder has no git repository: choose the root of the repository or run git init"));
        }

        if (probe["registered"]?.GetValue<bool>() == true)
        {
            return Error(400, L("проект уже есть в службе", "the project is already in the service"));
        }

        var root = JsonRead.Str(probe["path"]);
        var baseBranch = OneLine(JsonRead.Str(JsonRead.Or(form["base"], string.Empty)), 200);
        if (baseBranch.Length == 0)
        {
            return Error(400, L("укажите базовую ветку", "choose the base branch"));
        }

        if (!BranchName.IsValid(baseBranch))
        {
            return Error(400, L("недопустимое имя базовой ветки", "the base branch is not a valid git branch name"));
        }

        var store = new Store(root, _c.Clock);
        if (Count(form["concurrency"] ?? 1) is not { } concurrency)
        {
            return Error(400, L("число сессий — целое, не меньше 1", "the number of sessions is a whole number, at least 1"));
        }

        if (Count(form["review_concurrency"] ?? store.Config()["review_concurrency"]) is not { } reviews)
        {
            return Error(400, L("число ревьюеров — целое, не меньше 1", "the number of reviewers is a whole number, at least 1"));
        }

        if (store.Initialized)
        {
            var cfg = store.Config();
            if (JsonRead.Str(cfg["base_branch"]) != baseBranch)
            {
                store.SetConfig("base_branch", baseBranch);
            }

            if (JsonRead.Str(cfg["concurrency"]) != concurrency.ToString(System.Globalization.CultureInfo.InvariantCulture))
            {
                store.SetConfig("concurrency", concurrency);
            }

            if (Count(cfg["review_concurrency"]) != reviews)
            {
                store.SetConfig("review_concurrency", reviews);
            }
        }
        else
        {
            var seams = _c.Seams;
            var command = seams.Executable is { Length: > 0 } exe ? new[] { exe } : null;
            // the panel has no console for the lines of aiflow init: a step that did not go through (the GitHub labels) or
            // that was left for the user (launch.json with comments) is the error of the dialog, and the project is not added
            var failed = new List<string>();
            ProjectSetup.Init(root, store, new SetupTools(seams.Run, command, seams.Which, seams.Gh), baseBranch, concurrency,
                reviews, failed, failed);
            if (failed.Count > 0)
            {
                // the config written by this call goes away: the repository stays "not set up", so the next "Add" runs
                // the whole setup again (the other steps are idempotent) instead of registering it half done
                File.Delete(Path.Combine(store.Runs, "config.json"));
                return Error(400, string.Join("\n", failed));
            }
        }

        register(root);
        _c.Wake();
        return Ok(new JsonObject { ["key"] = PanelLinks.ProjectKey(root) });
    }

    // a whole number of at least 1, or null
    private static int? Count(JsonNode? value) =>
        int.TryParse(JsonRead.Str(value), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture,
            out var count) && count >= 1 ? count : null;
}
