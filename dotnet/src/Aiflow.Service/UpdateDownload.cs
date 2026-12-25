using System.Diagnostics;
using Aiflow.Core;

namespace Aiflow.Service;

/// <summary>
/// How far an update is: <paramref name="Percent"/> of <paramref name="Size"/> bytes are downloaded;
/// <paramref name="Preparing"/>: the differences are here, and <paramref name="Percent"/> of the new package is put
/// together from them (0 until its file begins to grow); <paramref name="Installing"/>: the package is complete and the
/// app is about to close.
/// </summary>
public sealed record UpdateProgress(string Version, long Size, int Percent, bool Preparing = false, bool Installing = false);

/// <summary>
/// The download of an update: the differences from the installed version (<paramref name="Deltas"/> bytes) when the
/// release has them, else the whole package (<paramref name="Full"/> bytes). <paramref name="Received"/>: the size of the
/// unfinished package on the disk.
/// </summary>
internal sealed record UpdateDownload(string Version, long Full, long Deltas, Func<long> Received)
{
    /// <summary>A download without any news for this long is given up: a dead connection would hold the update for ever.</summary>
    public static readonly TimeSpan Stall = TimeSpan.FromMinutes(3);

    // Velopack tells the download of the differences as 0-70%, then nothing until the package is put together from them
    private const int DeltasReceived = 70;

    /// <summary>Runs <paramref name="download"/> to its end and reports each step of it.</summary>
    public void Run(Func<Action<int>, CancellationToken, Task> download, Action<UpdateProgress> report, TimeSpan tick, TimeSpan stall)
    {
        using var giveUp = new CancellationTokenSource();
        var told = 0;
        var whole = Deltas == 0;
        var old = Received(); // a file that a stopped update has left
        var last = (Told: 0, Received: old);
        var prepared = 0;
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

            // the whole package comes instead of the differences when they did not fit (the percentage starts again), or at
            // once when they are too many or too large: only then its file grows before the differences are here
            whole |= now.Told < last.Told || (now.Told < DeltasReceived && now.Received > last.Received);
            var onDisk = now.Received == old ? 0 : (int)Math.Min(100, now.Received * 100 / Math.Max(1, Full));
            if (whole)
            {
                // the downloader tells every second percent, minutes apart on a slow line: the file on the disk is exact
                report(new UpdateProgress(Version, Full, Math.Max(onDisk, now.Told)));
            }
            else if (now.Told >= DeltasReceived)
            {
                prepared = Math.Max(prepared, onDisk); // the complete package gets another name: its file is "gone"
                report(new UpdateProgress(Version, Full, prepared, Preparing: true));
            }
            else
            {
                report(new UpdateProgress(Version, Deltas, now.Told * 100 / DeltasReceived));
            }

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
