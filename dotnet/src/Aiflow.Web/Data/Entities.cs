namespace Aiflow.Server.Data;

public class Node
{
    public required string Id { get; set; }

    public required string Name { get; set; }

    public required string PublicKey { get; set; }

    /// <summary>pending | approved | revoked</summary>
    public required string Status { get; set; }

    public DateTime CreatedAt { get; set; }

    public string? ApprovedBy { get; set; }

    public DateTime? ApprovedAt { get; set; }

    public DateTime? LastSeenAt { get; set; }

    public string? PluginVersion { get; set; }
}

public class Token
{
    public required string Hash { get; set; }

    public required string NodeId { get; set; }

    public Node? Node { get; set; }

    public DateTime ExpiresAt { get; set; }
}

public class Snapshot
{
    public required string NodeId { get; set; }

    public Node? Node { get; set; }

    public long Seq { get; set; }

    public required string Json { get; set; }

    public DateTime ReceivedAt { get; set; }
}

public class Command
{
    public Guid Id { get; set; }

    public required string NodeId { get; set; }

    public Node? Node { get; set; }

    public required string Project { get; set; }

    public required string Action { get; set; }

    public string? Payload { get; set; }

    /// <summary>queued | delivered | done | failed | expired</summary>
    public required string Status { get; set; }

    public required string IssuedBy { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime ExpiresAt { get; set; }

    public DateTime? DeliveredAt { get; set; }

    public string? Result { get; set; }
}

public class AuditEntry
{
    public long Id { get; set; }

    public DateTime At { get; set; }

    public required string Actor { get; set; }

    public string? Ip { get; set; }

    public required string Action { get; set; }

    public string? Details { get; set; }
}
