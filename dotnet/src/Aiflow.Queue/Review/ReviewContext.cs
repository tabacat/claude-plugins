using System.Text.Json.Nodes;
using Aiflow.Core;

namespace Aiflow.Queue.Review;

/// <summary>
/// The state of one review run (<c>CTX</c> of <c>review.py</c>): the project, the task, the PR, the round, the phase
/// the panel shows and the opencode session of the last reviewer run.
/// </summary>
public sealed class ReviewContext(TimeProvider? clock = null)
{
    private (string? Phase, JsonObject Detail)? _phase;

    /// <summary>The project root; null outside a project (nothing is written then).</summary>
    public string? Root { get; set; }

    /// <summary>The task of the PR; null when the PR has no task (nothing is written then).</summary>
    public JsonObject? Task { get; set; }

    public long? Pr { get; set; }

    public long? Round { get; set; }

    /// <summary>
    /// The base branch of the project (<c>base_branch</c>): the project's own instructions of the reviewer are read from it;
    /// null: the reviewer gets the instructions of the app.
    /// </summary>
    public string? BaseBranch { get; set; }

    /// <summary>The attached folders the reviewer may read (outside the repository): its permission allows them.</summary>
    public IReadOnlyList<string> Folders { get; set; } = [];

    /// <summary>When the current phase started (<c>phase_since</c>).</summary>
    public string? PhaseSince { get; private set; }

    /// <summary>The opencode session of the last reviewer run that had one (<c>reviewer_session</c>).</summary>
    public string? ReviewerSession { get; set; }

    /// <summary>The holder session of that run (<c>hosted_sid</c>): the next round continues it.</summary>
    public string? ReviewerHostedSid { get; set; }

    /// <summary>The CLI of the reviewer (<c>reviewer_tool</c>); null: OpenCode, as aiflow always ran it.</summary>
    public ReviewerTool? Tool { get; set; }

    /// <summary>
    /// The copy of <c>aiflow-holder</c> for an aiflow home, or the error, for a reviewer that runs in the holder (Codex);
    /// null: <see cref="Aiflow.Tools.Holder.HolderInstall.Ensure"/>.
    /// </summary>
    public Func<string, (string? Path, string? Error)>? Holder { get; set; }

    /// <summary>The clock of <c>at</c> and <c>since</c>.</summary>
    public TimeProvider Clock { get; } = clock ?? TimeProvider.System;

    /// <summary>Called with each <see cref="SetPhase"/> call, before anything else (a spy of the tests).</summary>
    public Action<string?, JsonObject>? OnPhase { get; set; }

    /// <summary>The name of the current phase; null when none is set.</summary>
    public string? PhaseName => _phase?.Phase;

    /// <summary>A detail value of the current phase (<c>CTX["phase"][1].get(key)</c>).</summary>
    public JsonNode? PhaseDetail(string key) => _phase?.Detail[key];

    /// <summary>
    /// <c>set_phase</c>: what the round does now, for the panel (<c>.aiflow/&lt;id&gt;/phase.json</c>): waiting for CI,
    /// the reviewer, the merge. Null ends the round and deletes the file. <c>since</c> is when the phase started: a new
    /// detail (what the reviewer reads) does not restart it. A file error never breaks the review.
    /// </summary>
    public void SetPhase(string? phase, JsonObject? detail = null)
    {
        detail ??= [];
        OnPhase?.Invoke(phase, detail);
        if (Root is null || Task is null)
        {
            return;
        }

        if (_phase is { } current && current.Phase == phase && JsonNode.DeepEquals(current.Detail, detail))
        {
            return;
        }

        if (_phase?.Phase != phase)
        {
            PhaseSince = Time.Iso(Clock);
        }

        _phase = (phase, (JsonObject)detail.DeepClone());
        var path = Path.Combine(Store.StateDir(Root), JsonRead.Str(Task["id"]), "phase.json");
        try
        {
            if (phase is null)
            {
                File.Delete(path);
            }
            else
            {
                var data = new JsonObject
                {
                    ["pid"] = Environment.ProcessId,
                    ["at"] = Time.Iso(Clock),
                    ["since"] = PhaseSince,
                    ["phase"] = phase,
                    ["pr"] = Pr,
                };
                foreach (var (key, value) in detail)
                {
                    data[key] = value?.DeepClone();
                }

                AiflowJson.Write(path, data);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // a hint for the panel must not break the review
        }
    }
}
