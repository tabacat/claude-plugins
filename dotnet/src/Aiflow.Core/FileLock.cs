using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// A lock between processes: a file with the owner's pid (<c>FileLock</c> of <c>aiflow_store.py</c>). Python and .NET
/// take the same file, so either engine sees the other's lock. A lock whose owner is dead, or whose pid now belongs to
/// another process, is taken over. The abandoned file is deleted only under a second file, <c>&lt;lock&gt;.takeover</c>,
/// opened without sharing: two processes that saw the same dead owner cannot delete each other's new lock.
/// </summary>
public sealed class FileLock(string path, double staleMinutes = 10, TimeProvider? clock = null)
{
    /// <summary>A file without a body is being written while it is younger than this; an older one is abandoned.</summary>
    private const double WritingMinutes = 0.1;

    private string _key = string.Empty;

    private enum Found
    {
        /// <summary>There is no file.</summary>
        Missing,

        /// <summary>The file cannot be read now: nothing is known about its owner.</summary>
        Unreadable,

        /// <summary>The file has no body: it is being written, or its writer stopped before it wrote.</summary>
        Empty,

        /// <summary>The file names its owner.</summary>
        Body,
    }

    public string Path { get; } = path;

    /// <summary>Kept for the Python signature; staleness is decided by the owner's life (<see cref="ProcessInfo.OwnerAlive"/>).</summary>
    public double StaleMinutes { get; } = staleMinutes;

    public bool Held { get; private set; }

    /// <summary>
    /// The guard of the takeover. It is never deleted: a delete would bring back the race it closes. The system releases
    /// it when its process dies.
    /// </summary>
    private string TakeoverPath => Path + ".takeover";

    /// <summary>
    /// <c>acquire</c>: creates the file; while another live process holds it, tries again every 0.5 s until
    /// <paramref name="waitSeconds"/> pass. A file that has no body yet and is younger than 6 s is being written: wait
    /// 0.2 s. A file that cannot be read counts as held. <paramref name="extra"/> goes into the body after <c>pid</c> and
    /// <c>at</c>; the last field <c>key</c> is a random value of this acquisition (<see cref="Release"/>).
    /// </summary>
    public bool Acquire(double waitSeconds = 0, JsonObject? extra = null)
    {
        var watch = Stopwatch.StartNew();
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(Path))!);
        var key = Guid.NewGuid().ToString("N");
        var missing = 0;
        while (true)
        {
            try
            {
                using (var stream = new FileStream(Path, FileMode.CreateNew, FileAccess.Write,
                    FileShare.ReadWrite | FileShare.Delete))
                {
                    stream.Write(Encoding.ASCII.GetBytes(AiflowJson.Dumps(Body(extra, key))));
                }

                _key = key;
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

                missing = 0;
            }

            var (found, info) = ReadFile();
            if (found == Found.Missing)
            {
                continue; // released in between
            }

            if (found == Found.Empty && FileAgeMinutes() < WritingMinutes)
            {
                Thread.Sleep(200); // the file was just created, the pid is not written yet
                continue;
            }

            if (found != Found.Unreadable && ProcessInfo.OwnerAlive(info) == 0 && RemoveAbandoned())
            {
                continue;
            }

            if (watch.Elapsed.TotalSeconds >= waitSeconds)
            {
                return false;
            }

            Thread.Sleep(500);
        }
    }

    /// <summary>
    /// <c>release</c>: deletes the file if this object holds it. A file with the <c>key</c> of another acquisition is the
    /// lock of its new owner and stays. On Windows a program that reads the file can refuse the delete for a moment: it is
    /// tried again for 2 s, because a lock left by a live process keeps everyone out.
    /// </summary>
    public void Release()
    {
        if (Held && ReadFile().Body?["key"] is { } key && JsonRead.AsString(key) != _key)
        {
            Held = false;
            return;
        }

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
    public long Owner() => ProcessInfo.OwnerAlive(AiflowJson.Read(Path) as JsonObject ?? []);

    /// <summary><c>data</c>: the body of the lock file, if its owner is alive.</summary>
    public JsonObject? Data()
    {
        var info = AiflowJson.Read(Path) as JsonObject ?? [];
        return ProcessInfo.OwnerAlive(info) != 0 ? info : null;
    }

    private JsonObject Body(JsonObject? extra, string key)
    {
        var body = new JsonObject { ["pid"] = Environment.ProcessId, ["at"] = Time.Iso(clock) };
        foreach (var (name, value) in extra ?? [])
        {
            body[name] = value?.DeepClone();
        }

        body.Remove("key"); // the last field
        body["key"] = key;
        return body;
    }

    // Deletes the abandoned lock file under the guard. The caller saw a dead owner, but another process may have taken the
    // lock over since then: the file is read again. True: the file is worth another try at once; false: somebody else
    // takes it over now, holds it or keeps it open.
    private bool RemoveAbandoned()
    {
        FileStream guard;
        try
        {
            guard = new FileStream(TakeoverPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }

        using (guard)
        {
            var (found, info) = ReadFile();
            if (found == Found.Missing || (found == Found.Empty && FileAgeMinutes() < WritingMinutes))
            {
                return true;
            }

            if (found == Found.Unreadable || ProcessInfo.OwnerAlive(info) != 0)
            {
                return false;
            }

            try
            {
                File.Delete(Path);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }
    }

    // The lock file as it is now. A read error is not "no owner": the file may be the lock of a live process.
    private (Found Found, JsonObject? Body) ReadFile()
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return AiflowJson.TryParse(Encoding.UTF8.GetString(AiflowJson.ReadShared(Path)), out var node)
                    && node is JsonObject { Count: > 0 } body
                    ? (Found.Body, body)
                    : (Found.Empty, null);
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
            {
                return (Found.Missing, null);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                if (attempt == 9)
                {
                    return (Found.Unreadable, null);
                }

                Thread.Sleep(50);
            }
        }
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
