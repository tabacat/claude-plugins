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
    /// <summary>Sessions older than this are read again.</summary>
    public static readonly TimeSpan SessionsTtl = TimeSpan.FromSeconds(3);

    /// <summary>How long a request waits for stale sessions.</summary>
    public static readonly TimeSpan StaleWait = TimeSpan.FromSeconds(3);

    private readonly ConcurrentDictionary<string, Entry> _entries = new(StringComparer.Ordinal);

    public (JsonObject? Sessions, string RepoUrl, bool Loaded) Get(string key, Store store) =>
        _entries.GetOrAdd(key, _ => new Entry(seams, store.Root)).State();

    /// <summary>The cache entry of one project (for tests).</summary>
    public Entry Of(string key, Store store) => _entries.GetOrAdd(key, _ => new Entry(seams, store.Root));

    /// <summary>The sessions and the repository address of one project.</summary>
    public sealed class Entry
    {
        private readonly ServiceSeams _seams;
        private readonly string _root;
        private readonly object _gate = new();
        private readonly ManualResetEventSlim _done = new(true);
        private string? _repoUrl;
        private bool _lookingUp;

        internal Entry(ServiceSeams seams, string root)
        {
            _seams = seams;
            _root = root;
            _repoUrl = RepoUrls.Known(root);
        }

        /// <summary>The sessions known now.</summary>
        public IReadOnlyDictionary<string, JsonObject> Sessions { get; set; } = new Dictionary<string, JsonObject>();

        /// <summary>When the sessions were read; the start of time: never.</summary>
        public DateTimeOffset SessionsAt { get; set; } = DateTimeOffset.MinValue;

        /// <summary>The sessions were read at least once.</summary>
        public bool Loaded { get; set; }

        /// <summary>A refresh in the background has ended (also when there is none).</summary>
        public ManualResetEventSlim Done => _done;

        /// <summary>Starts a refresh in the background when the sessions are stale; one at a time.</summary>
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

        /// <summary>The sessions for one panel request.</summary>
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
            IReadOnlyDictionary<string, JsonObject>? sessions;
            try
            {
                sessions = _seams.Sessions(_root).Sessions();
            }
            catch (AiflowError)
            {
                sessions = Sessions;
            }
#pragma warning disable CA1031 // a failed refresh must not end the service: the next request tries again
            catch (Exception)
#pragma warning restore CA1031
            {
                sessions = null;
            }

            // the time of the read is there before the end of the refresh is signalled: else old sessions count as fresh
            lock (_gate)
            {
                if (sessions is not null)
                {
                    (Sessions, Loaded) = (sessions, true);
                }

                SessionsAt = _seams.Clock.GetUtcNow();
            }

            _done.Set(); // also on failure: else each request would wait StaleWait
            if (sessions is not null)
            {
                LookUpRepoUrl(); // the request waits only for the sessions; the address waits for the next one
            }
        }

        // gh is slow and the sessions may be read again meanwhile: one lookup at a time, and it touches only the address
        private void LookUpRepoUrl()
        {
            lock (_gate)
            {
                if (_lookingUp || !string.IsNullOrEmpty(_repoUrl))
                {
                    return;
                }

                _lookingUp = true;
            }

            try
            {
                var url = _seams.Gh(_root).RepoUrl();
                if (url.Length > 0)
                {
                    lock (_gate)
                    {
                        _repoUrl = url;
                    }

                    RepoUrls.Save(_root, url);
                }
            }
#pragma warning disable CA1031 // a failed lookup must not end the service: a later refresh tries again
            catch (Exception)
#pragma warning restore CA1031
            {
            }
            finally
            {
                lock (_gate)
                {
                    _lookingUp = false;
                }
            }
        }
    }
}
