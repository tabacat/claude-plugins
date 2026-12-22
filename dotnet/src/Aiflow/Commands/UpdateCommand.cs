using Aiflow.Core;
using Aiflow.Service.Harness;
using static Aiflow.Core.Lang;

namespace Aiflow.Commands;

/// <summary>
/// <c>aiflow update [--check] [--channel stable|prerelease] [--harness &lt;name&gt;]…</c>: the newest GitHub release of the
/// app on the update channel (<c>--channel</c> saves it to <c>update_channel</c> of <c>config.json</c> first); without <c>--check</c>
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
        var harnesses = names.Count > 0 ? new Harnesses(c.Seams.HarnessEnv).Resolve(names, Harnesses.PluginUpdate) : [];
        if (c.Args.Str("channel") is { } channel)
        {
            // saved before the check: the check and the update read the channel from config.json
            if (GlobalSettings.Set(GlobalSettings.UpdateChannel, channel) is { } error)
            {
                throw new AiflowError(error);
            }

            c.Print(L($"канал обновлений: {channel}", $"update channel: {channel}"));
        }

        var check = c.Seams.CheckUpdate();
        var current = JsonRead.Str(check["current"]);
        if (!JsonRead.Truthy(check["latest"]))
        {
            c.Print(L($"aiflow {current}: выпусков приложения на GitHub нет", $"aiflow {current}: there are no app releases on GitHub"));
        }
        else if (!JsonRead.Truthy(check["update"]))
        {
            var latest = JsonRead.Str(check["latest"]);
            c.Print(BuildInfo.IsDevVersion(current)
                ? L($"aiflow {current} — сборка для разработки; последний выпуск: {latest}", $"aiflow {current} is a development build; the latest release: {latest}")
                : L($"aiflow {current} — последняя версия", $"aiflow {current} is the latest version"));
        }
        else
        {
            var latest = JsonRead.Str(check["latest"]);
            c.Print(L($"aiflow {current} → {latest}: {JsonRead.Str(check["latest_url"])}", $"aiflow {current} → {latest}: {JsonRead.Str(check["latest_url"])}"));
            if (c.Args.Flag("check"))
            {
                return 0;
            }

            var told = -1;
            c.Print(c.Seams.ApplyUpdate(p =>
            {
                if (p.Percent / 10 == told || p.Installing)
                {
                    return;
                }

                told = p.Percent / 10;
                c.Print(L($"скачиваю {p.Size / 1_000_000} МБ: {told * 10}%", $"downloading {p.Size / 1_000_000} MB: {told * 10}%"));
            }));
        }

        return c.Args.Flag("check") ? 0 : HarnessCommands.Steps(c, harnesses, h => h.UpdatePlugin());
    }
}
