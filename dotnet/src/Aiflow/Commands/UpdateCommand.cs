using Aiflow.Core;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow update [--check]</c>: the newest GitHub release of the app; without <c>--check</c> installs it (Windows: the
/// app restarts with the new version) or prints the <c>install.sh</c> command (Linux). Never runs by itself.
/// </summary>
public static class UpdateCommand
{
    public static int Run(CliContext c)
    {
        var check = c.Seams.CheckUpdate();
        var current = Py.Str(check["current"]);
        if (!Py.Truthy(check["latest"]))
        {
            c.Print(L($"aiflow {current}: выпусков приложения на GitHub нет", $"aiflow {current}: there are no app releases on GitHub"));
            return 0;
        }

        var latest = Py.Str(check["latest"]);
        if (!Py.Truthy(check["update"]))
        {
            c.Print(BuildInfo.IsDevVersion(current)
                ? L($"aiflow {current} — сборка для разработки; последний выпуск: {latest}", $"aiflow {current} is a development build; the latest release: {latest}")
                : L($"aiflow {current} — последняя версия", $"aiflow {current} is the latest version"));
            return 0;
        }

        c.Print(L($"aiflow {current} → {latest}: {Py.Str(check["latest_url"])}", $"aiflow {current} → {latest}: {Py.Str(check["latest_url"])}"));
        if (c.Args.Flag("check"))
        {
            return 0;
        }

        c.Print(c.Seams.ApplyUpdate());
        return 0;
    }
}
