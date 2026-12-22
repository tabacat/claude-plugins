using System.Collections.Concurrent;
using System.Text.Json.Nodes;
using Aiflow.Core;
using Aiflow.Server.Modes;

namespace Aiflow.Service;

/// <summary>
/// The sessions (the session files of aiflow, no program runs) and the repository address (<c>gh</c>, slow) of every
/// project of the service panel. A panel request does not wait for them the first time: a background thread refreshes
/// them; stale sessions are waited for at most <see cref="StaleWait"/>. The repository address is kept in
/// <c>repo_urls.json</c> of the home between restarts.
/// </summary>
public sealed class SessionCache(ServiceSeams seams) : ISessionCache
{
    /// <summary><c>SESSIONS_TTL</c>: sessions older than this are read again.</summary>
    public static readonly TimeSpan SessionsTtl = TimeSpan.FromSeconds(3);

    /// <summary><c>STALE_WAIT</c>: how long a request waits for stale sessions.</summary>
    public static readonly TimeSpan StaleWait = TimeSpan.FromSeconds(3);

    private static readonly object RepoUrlsGate = new();

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public (JsonObject? Sessions, string RepoUrl, bool Loaded) Get(string key, Store store) =>
        _entries.GetOrAdd(key, _ => new Entry(seams, store.Root)).State();

    /// <summary>The cache entry of one project (for tests).</summary>
    public Entry Of(string key, Store store) => _entries.GetOrAdd(key, _ => new Entry(seams, store.Root));

    private static string RepoUrlsPath() => Path.Combine(ServiceClient.Home(), "repo_urls.json");

    private static JsonObject RepoUrls() => AiflowJson.Read(RepoUrlsPath()) as JsonObject ?? [];

    private static void SaveRepoUrl(string root, string url)
    {
        lock (RepoUrlsGate)
        {
            var data = RepoUrls();
            if (!JsonRead.Truthy(data[root]) || JsonRead.Str(data[root]) != url)
            {
                data[root] = url;
                Directory.CreateDirectory(ServiceClient.Home());
                AiflowJson.Write(RepoUrlsPath(), data);
            }
        }
    }

    /// <summary>The sessions and the repository address of one project.</summary>
    public sealed class Entry
    {
        private readonly ServiceSeams _seams;
        private readonly string _root;
        private readonly object _gate = new();
        private readonly ManualResetEventSlim _done = new(true);
        private string? _repoUrl;

        internal Entry(ServiceSeams seams, string root)
        {
            _seams = seams;
            _root = root;
            var known = RepoUrls()[RealPath.Pure(root)];
            _repoUrl = JsonRead.Truthy(known) ? JsonRead.Str(known) : null;
        }

        /// <summary>The sessions known now.</summary>
        public IReadOnlyDictionary<string, JsonObject> Sessions { get; set; } = new Dictionary<string, JsonObject>();

        /// <summary>When the sessions were read; the start of time: never.</summary>
        public DateTimeOffset SessionsAt { get; set; } = DateTimeOffset.MinValue;

        /// <summary>The sessions were read at least once.</summary>
        public bool Loaded { get; set; }

        /// <summary>A refresh in the background has ended (also when there is none).</summary>
        public ManualResetEventSlim Done => _done;

        /// <summary><c>refresh</c>: a refresh in the background when the sessions are stale; one at a time.</summary>
        public void Refresh()
        {
            lock (_gate)
            {
                if (!_done.IsSet || _seams.Clock.GetUtcNow() - SessionsAt <= SessionsTtl)
                {
                    return;
                }

                _done.Reset();
            }

            new Thread(Load) { IsBackground = true, Name = "aiflow-sessions" }.Start();
        }

        /// <summary><c>state</c>: the sessions for one panel request.</summary>
        public (JsonObject? Sessions, string RepoUrl, bool Loaded) State()
        {
            Refresh();
            if (Loaded)
            {
                _done.Wait(StaleWait); // the first load is not waited for
            }

            lock (_gate)
            {
                var sessions = new JsonObject();
                foreach (var (id, s) in Sessions)
                {
                    sessions[id] = s.DeepClone();
                }

                return (sessions, _repoUrl ?? string.Empty, Loaded);
            }
        }

        private void Load()
        {
            try
            {
                IReadOnlyDictionary<string, JsonObject> sessions;
                try
                {
                    sessions = _seams.Sessions(_root).Sessions();
                }
                catch (AiflowError)
                {
                    sessions = Sessions;
                }

                lock (_gate)
                {
                    (Sessions, Loaded) = (sessions, true);
                }

                _done.Set(); // the request waits only for the sessions; the address waits for the next one
                if (string.IsNullOrEmpty(_repoUrl))
                {
                    string url;
                    try
                    {
                        url = _seams.Gh(_root).RepoUrl();
                    }
                    catch (AiflowError)
                    {
                        url = string.Empty;
                    }

                    if (url.Length > 0)
                    {
                        _repoUrl = url;
                        SaveRepoUrl(RealPath.Pure(_root), url);
                    }
                }
            }
#pragma warning disable CA1031 // a failed refresh must not end the service: the next request tries again
            catch (Exception)
#pragma warning restore CA1031
            {
            }
            finally
            {
                lock (_gate)
                {
                    SessionsAt = _seams.Clock.GetUtcNow();
                }

                _done.Set(); // also on failure: else each request would wait StaleWait
            }
        }
    }
}
