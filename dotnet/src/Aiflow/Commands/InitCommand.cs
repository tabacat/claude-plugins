using Aiflow.Core;
using Aiflow.Service;
using Aiflow.Tools;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow init</c>: sets up the repository for the queue through <see cref="ProjectSetup.Init"/> (the same steps as
/// "Add project" of the panel) and adds the project to the service registry.
/// </summary>
public static class InitCommand
{
    public static int Run(CliContext c)
    {
        var root = c.Root;
        var store = c.Store(root);
        var seams = c.Seams;
        var tools = new SetupTools(seams.RunProcess, seams.Command(), seams.Which, seams.Gh ?? GH.Create);
        var created = ProjectSetup.Init(root, store, tools);
        if (seams.Service.Register(root))
        {
            created.Add(L("проект добавлен в службу aiflow (~/.aiflow/projects.json)",
                "the project is added to the aiflow service (~/.aiflow/projects.json)"));
        }

        c.Print(L("Готово:", "Done:") + "\n  " + string.Join("\n  ", created));
        var b = JsonRead.Str(store.Config()["base_branch"]);
        c.Print(L("\nДальше:\n"
            + "  1. По желанию выберите модель ревьюера: .aiflow/config.json → reviewer_model (список — opencode models).\n"
            + "     Без неё ревьюер возьмёт модель OpenCode по умолчанию.\n"
            + $"  2. Заполните .github/workflows/ci.yml и сделайте job обязательной проверкой для {b}.\n"
            + "  3. Добавьте в .claude/settings.json allow-правила для сборки и тестов проекта.\n"
            + "  4. Закоммитьте .claude/settings.json, .github/, docs/.\n"
            + "  5. aiflow doctor",
            "\nNext:\n"
            + "  1. Optional: choose the reviewer model in .aiflow/config.json → reviewer_model (the list: opencode models).\n"
            + "     Without it the reviewer runs the default model of OpenCode.\n"
            + $"  2. Fill in .github/workflows/ci.yml and make the job a required check for {b}.\n"
            + "  3. Add allow rules for the project build and tests to .claude/settings.json.\n"
            + "  4. Commit .claude/settings.json, .github/, docs/.\n"
            + "  5. aiflow doctor"));
        return 0;
    }

    /// <summary><see cref="ProjectSetup.SetupDesktopPreview"/>: the aiflow panel in <c>.claude/launch.json</c>.</summary>
    public static string SetupDesktopPreview(string root, IReadOnlyList<string>? command) =>
        ProjectSetup.SetupDesktopPreview(root, command);
}
