using System.Diagnostics;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>
/// How far an update is: <paramref name="Percent"/> of <paramref name="Size"/> bytes are downloaded;
/// <paramref name="Installing"/>: the download is complete and the app is about to close.
/// </summary>
public sealed record UpdateProgress(string Version, long Size, int Percent, bool Installing = false);

/// <summary>
/// The download of an update: the differences from the installed version (<paramref name="Deltas"/> bytes) when the
/// release has them, else the whole package (<paramref name="Full"/> bytes). <paramref name="Received"/>: the size of the
/// unfinished package on the disk.
/// </summary>
internal sealed record UpdateDownload(string Version, long Full, long Deltas, Func<long> Received)
{
    /// <summary>A download without any news for this long is given up: a dead connection would hold the update for ever.</summary>
    public static readonly TimeSpan Stall = TimeSpan.FromMinutes(3);

    /// <summary>Runs <paramref name="download"/> to its end and reports each step of it.</summary>
    public void Run(Func<Action<int>, CancellationToken, Task> download, Action<UpdateProgress> report, TimeSpan tick, TimeSpan stall)
    {
        using var giveUp = new CancellationTokenSource();
        var told = 0;
        var whole = Deltas == 0;
        var last = (Told: 0, Received: 0L);
        var news = Stopwatch.StartNew();
        report(new UpdateProgress(Version, whole ? Full : Deltas, 0));
        var task = Task.Run(() => download(p => Volatile.Write(ref told, p), giveUp.Token), CancellationToken.None);
        while (Task.WaitAny([task], tick) < 0)
        {
            var now = (Told: Volatile.Read(ref told), Received: Received());
            if (now == last)
            {
                if (news.Elapsed > stall)
                {
                    giveUp.Cancel();
                }

                continue;
            }

            whole |= now.Told < last.Told; // the differences did not fit: the whole package comes instead
            // the downloader tells every second percent, minutes apart on a slow line: the file on the disk is exact
            var percent = whole && Deltas == 0 ? (int)Math.Min(100, now.Received * 100 / Math.Max(1, Full)) : now.Told;
            report(new UpdateProgress(Version, whole ? Full : Deltas, percent));
            last = now;
            news.Restart();
        }

        try
        {
            task.GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (giveUp.IsCancellationRequested)
        {
            throw new AiflowError(Lang.L("скачивание остановилось: данные перестали приходить. Попробуйте ещё раз",
                "the download has stopped: no more data came. Try again"));
        }
    }
}
