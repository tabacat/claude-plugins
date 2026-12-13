namespace Aiflow.Server.Commands;

/// <summary>Actions a user may send to a node through the server (list 4.7); every other action stays local.</summary>
public static class RemoteActions
{
    public const string GetSettings = "get_settings";

    public const string Enqueue = "enqueue";

    public static readonly IReadOnlySet<string> All = new HashSet<string>(StringComparer.Ordinal)
    {
        "tick",
        "pause",
        "resume",
        "retry",
        "approve",
        "undo",
        "cancel",
        "amend",
        "after",
        "set_description",
        "set_explorer",
        "set_reviewer_model",
        Enqueue,
        GetSettings,
    };

    /// <summary>Top-level keys of <c>get_settings</c> data that never leave the server.</summary>
    public static readonly string[] HiddenSettings = ["test_command", "worktree_setup"];
}
