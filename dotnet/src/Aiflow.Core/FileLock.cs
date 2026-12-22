using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// A lock between processes: a file with the owner's pid (<c>FileLock</c> of <c>aiflow_store.py</c>). Python and .NET
/// take the same file, so either engine sees the other's lock. A lock whose owner is dead, or whose pid now belongs to
/// another process, is taken over.
/// </summary>
public sealed class FileLock(string path, double staleMinutes = 10, TimeProvider? clock = null)
{
    public string Path { get; } = path;

    /// <summary>Kept for the Python signature; staleness is decided by the owner's life (<see cref="ProcessInfo.OwnerAlive"/>).</summary>
    public double StaleMinutes { get; } = staleMinutes;

    public bool Held { get; private set; }

    /// <summary>
    /// <c>acquire</c>: creates the file; while another live process holds it, tries again every 0.5 s until
    /// <paramref name="waitSeconds"/> pass. A file that has no body yet and is younger than 6 s is being written: wait
    /// 0.2 s. <paramref name="extra"/> goes into the body after <c>pid</c> and <c>at</c>.
    /// </summary>
    public bool Acquire(double waitSeconds = 0, JsonObject? extra = null)
    {
        var deadline = Stopwatch.StartNew();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        var missing = 0;
        while (true)
        {
            try
            {
                using (var stream = new FileStream(Path, FileMode.CreateNew, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    stream.Write(Encoding.ASCII.GetBytes(PyJson.Dumps(Body(extra))));
                }

                Held = true;
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (!File.Exists(Path))
                {
                    // Not "the file exists": a delete was pending, or the folder refuses. A few more tries, then the error.
                    if (++missing > 20)
                    {
                        throw;
                    }

                    Thread.Sleep(50);
                    continue;
                }
            }

            var info = PyJson.Read(Path) as JsonObject;
            if ((info is null || info.Count == 0) && FileAgeMinutes() < 0.1)
            {
                Thread.Sleep(200); // the file was just created, the pid is not written yet
                continue;
            }

            if (ProcessInfo.OwnerAlive(info) == 0)
            {
                try
                {
                    File.Delete(Path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    // another process took it over first
                }

                continue;
            }

            if (deadline.Elapsed.TotalSeconds >= waitSeconds)
            {
                return false;
            }

            Thread.Sleep(500);
        }
    }

    /// <summary>
    /// <c>release</c>: deletes the file if this object holds it. On Windows a program that reads the file can refuse the
    /// delete for a moment: it is tried again for 2 s, because a lock left by a live process keeps everyone out.
    /// </summary>
    public void Release()
    {
        for (var attempt = 0; Held; attempt++)
        {
            try
            {
                File.Delete(Path);
                Held = false;
            }
            catch (DirectoryNotFoundException)
            {
                Held = false;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException && attempt < 39)
            {
                Thread.Sleep(50);
            }
        }
    }

    /// <summary><c>owner</c>: the pid of the live owner, or 0.</summary>
    public long Owner() => ProcessInfo.OwnerAlive(PyJson.Read(Path) as JsonObject ?? []);

    /// <summary><c>data</c>: the body of the lock file, if its owner is alive.</summary>
    public JsonObject? Data()
    {
        var info = PyJson.Read(Path) as JsonObject ?? [];
        return ProcessInfo.OwnerAlive(info) != 0 ? info : null;
    }

    private JsonObject Body(JsonObject? extra)
    {
        var body = new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = Time.Iso(clock) };
        foreach (var (key, value) in extra ?? [])
        {
            body[key] = value?.DeepClone();
        }

        return body;
    }

    // the age of the file by the real clock: its time stamp is set by the file system
    private double FileAgeMinutes()
    {
        try
        {
            var info = new FileInfo(Path);
            return info.Exists ? (DateTime.UtcNow - info.LastWriteTimeUtc).TotalSeconds / 60 : 1e9;
        }
        catch (IOException)
        {
            return 1e9;
        }
    }
}
