using System.Text.Json.Nodes;

namespace Aiflow.Core;

/// <summary>
/// The record of an approved review round (<c>approved.json</c> of the task, <see cref="Store.ApprovedPath"/>): the queue
/// accepts an approval only with it and only for its commit; the next round does not review the same diff again. Nothing
/// else reads or writes the fields of the file. A value of a wrong type is the same as no value.
/// </summary>
/// <param name="PatchId">The fingerprint of the approved diff; empty when it could not be computed.</param>
/// <param name="Round">The number of the round.</param>
/// <param name="Head">The approved commit.</param>
/// <param name="At">When it was approved.</param>
/// <param name="Amendments">The number of the last amendment that the approval covers.</param>
public sealed record ReviewApproval(string? PatchId, long? Round, string? Head, string? At, long Amendments)
{
    /// <summary>The record, or null when there is no file or it holds no JSON object.</summary>
    public static ReviewApproval? Read(string path) =>
        PyJson.Read(path) is JsonObject o
            ? new ReviewApproval(Py.AsString(o["patch_id"]), Py.Int(o["round"]), Py.AsString(o["head"]), Py.AsString(o["at"]),
                Py.Int(o["amendments"]) ?? 0)
            : null;

    /// <summary>Deletes the record; no file is not an error.</summary>
    public static void Delete(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    public void Write(string path) => PyJson.Write(path, new JsonObject
    {
        ["patch_id"] = PatchId ?? string.Empty,
        ["round"] = Round,
        ["head"] = Head,
        ["at"] = At,
        ["amendments"] = Amendments,
    });

    /// <summary>The record is for the commit <paramref name="head"/>. A record without a commit is for none.</summary>
    public bool IsFor(JsonNode? head) => !string.IsNullOrEmpty(Head) && Head == Py.AsString(head);

    /// <summary>
    /// The record covers the diff <paramref name="patchId"/> and the amendments up to <paramref name="lastAmendment"/>.
    /// An unknown diff is never covered.
    /// </summary>
    public bool Covers(string? patchId, long lastAmendment) =>
        !string.IsNullOrEmpty(patchId) && PatchId == patchId && Amendments >= lastAmendment;
}
