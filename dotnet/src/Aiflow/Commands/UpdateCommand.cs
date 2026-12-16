using Aiflow.Core;
using Aiflow.Service.Harness;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow update [--check] [--harness &lt;name&gt;]…</c>: the newest GitHub release of the app; without <c>--check</c>
/// installs it (Windows: the app restarts with the new version) or prints the <c>install.sh</c> command (Linux). Never
/// runs by itself. With <c>--harness</c> the plugin of each named harness is updated after the app step (also when the
/// app is already the latest); the names are checked before anything runs, and a failed app step runs no plugin step
/// (a newer plugin can need the newer app).
/// </summary>
public static class UpdateCommand
{
    public static int Run(CliContext c)
    {
        var names = c.Args.List("harness");
        var harnesses = names.Count > 0 ? new Harnesses(c.Seams.HarnessEnv).Resolve(names, pluginUpdate: true) : [];
        var check = c.Seams.CheckUpdate();
        var current = Py.Str(check["current"]);
        if (!Py.Truthy(check["latest"]))
        {
            c.Print(L($"aiflow {current}: выпусков приложения на GitHub нет", $"aiflow {current}: there are no app releases on GitHub"));
        }
        else if (!Py.Truthy(check["update"]))
        {
            var latest = Py.Str(check["latest"]);
            c.Print(BuildInfo.IsDevVersion(current)
                ? L($"aiflow {current} — сборка для разработки; последний выпуск: {latest}", $"aiflow {current} is a development build; the latest release: {latest}")
                : L($"aiflow {current} — последняя версия", $"aiflow {current} is the latest version"));
        }
        else
        {
            var latest = Py.Str(check["latest"]);
            c.Print(L($"aiflow {current} → {latest}: {Py.Str(check["latest_url"])}", $"aiflow {current} → {latest}: {Py.Str(check["latest_url"])}"));
            if (c.Args.Flag("check"))
            {
                return 0;
            }

            c.Print(c.Seams.ApplyUpdate());
        }

        return c.Args.Flag("check") ? 0 : HarnessCommands.Steps(c, harnesses, h => h.UpdatePlugin());
    }
}
