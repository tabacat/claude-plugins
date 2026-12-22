using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>The check for a newer app release, one per service: it remembers the version it already logged.</summary>
internal sealed class ReleaseCheck(ServiceSeams seams, Action<string> log)
{
    /// <summary>The newer app version that the last update check found; null: none or not checked.</summary>
    public string? NewerRelease { get; private set; }

    /// <summary>
    /// Checks the app releases (<see cref="ServiceSeams.CheckUpdate"/>) and writes one log line for a version not seen
    /// before. Applies nothing: the user updates from the panel or with <c>aiflow update</c>.
    /// </summary>
    public void CheckRelease()
    {
#pragma warning disable CA1031 // a failed check (no network, not installed) must not stop the service
        try
        {
            var r = seams.CheckUpdate();
            var latest = JsonRead.Truthy(r["update"]) ? JsonRead.Str(r["latest"]) : null;
            if (latest is not null && latest != NewerRelease)
            {
                log($"доступна версия aiflow {latest} (сейчас {BuildInfo.Current}): обновить — в панели или aiflow update");
            }

            NewerRelease = latest;
        }
        catch (Exception e)
        {
            log($"проверка обновления не удалась: {e.Message}");
        }
#pragma warning restore CA1031
    }
}
