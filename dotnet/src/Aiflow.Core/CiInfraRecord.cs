using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The reruns of CI jobs that failed without a failed step (no runner came, or it vanished): one record per project,
/// <c>{job name: {n, at, url, told}}</c> (<c>infra_reruns</c> and its helpers of <c>aiflow_store.py</c>). Both the review
/// round (its own process) and the check of the base branch keep it. So it was: the count lived in the task and was reset
/// by another outcome of the round, a new task and a new commit of the base started from zero, and the same job without a
/// runner was rerun for hours.
/// </summary>
public static class CiInfraRecord
{
    /// <summary><c>CI_INFRA_FILE</c>.</summary>
    public const string FileName = "ci_infra_reruns.json";

    /// <summary><c>CI_INFRA_RERUNS</c>: reruns of one job; after that it is no one-off runner failure but a reason to call a human.</summary>
    public const int Limit = 3;

    /// <summary><c>infra_reruns</c>: the record. No file or a broken one: an empty record.</summary>
    public static JsonObject Read(string root)
    {
        var rec = new JsonObject();
        if (AiflowJson.Read(PathOf(root)) is JsonObject data)
        {
            foreach (var (k, v) in data)
            {
                if (v is JsonObject o)
                {
                    rec[k] = o.DeepClone();
                }
            }
        }

        return rec;
    }

    /// <summary><c>bump_infra_reruns</c>: a rerun was asked for: +1 to each job. → the new record.</summary>
    public static JsonObject Bump(string root, IEnumerable<string> jobs, string url, TimeProvider? clock = null)
    {
        var rec = Read(root);
        var at = Time.Iso(clock);
        foreach (var j in jobs)
        {
            var entry = rec[j] as JsonObject ?? [];
            var n = Reruns(entry) + 1;
            entry["n"] = n;
            entry["at"] = at;
            entry["url"] = url;
            rec[j] = entry;
        }

        Save(root, rec);
        return rec;
    }

    /// <summary><c>forget_infra_reruns</c>: the jobs passed: they leave the record (null: all of them).</summary>
    public static void Forget(string root, IEnumerable<string>? jobs = null)
    {
        var rec = Read(root);
        if (rec.Count == 0)
        {
            return;
        }

        if (jobs is null)
        {
            Save(root, []);
            return;
        }

        var gone = jobs.Where(rec.ContainsKey).Distinct().ToList();
        foreach (var j in gone)
        {
            rec.Remove(j);
        }

        if (gone.Count > 0)
        {
            Save(root, rec);
        }
    }

    /// <summary><c>exhausted_infra_jobs</c>: the jobs that were already rerun <paramref name="limit"/> times.</summary>
    public static List<string> Exhausted(JsonObject rec, IEnumerable<string> jobs, int limit = Limit) =>
        [.. jobs.Where(j => Reruns(rec[j] as JsonObject) >= limit)];

    /// <summary><c>tell_infra_jobs</c>: marks that the human was told about these jobs. → those not told before.</summary>
    public static List<string> Tell(string root, IEnumerable<string> jobs, TimeProvider? clock = null)
    {
        var rec = Read(root);
        var at = Time.Iso(clock);
        List<string> fresh = [.. jobs.Where(j => rec[j] is JsonObject o && !JsonRead.Truthy(o["told"]))];
        foreach (var j in fresh)
        {
            ((JsonObject)rec[j]!)["told"] = at;
        }

        if (fresh.Count > 0)
        {
            Save(root, rec);
        }

        return fresh;
    }

    private static string PathOf(string root) => Path.Combine(Store.StateDir(root), FileName);

    // atomic: two writers lose at most one increment, but do not break the file
    private static void Save(string root, JsonObject rec)
    {
        if (rec.Count > 0)
        {
            AiflowJson.Write(PathOf(root), rec);
            return;
        }

        try
        {
            File.Delete(PathOf(root));
        }
        catch (DirectoryNotFoundException)
        {
            // nothing to delete
        }
    }

    private static int Reruns(JsonObject? entry) => (int)(JsonRead.Int(entry?["n"]) ?? 0);
}
