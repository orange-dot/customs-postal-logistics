namespace CenterRuntime.Postgres;

internal sealed class LineAggregateEntity
{
    public string LineId { get; set; } = string.Empty;
    public long AggregateRevision { get; set; }
    public long LineOwnerEpoch { get; set; }
    public string SnapshotJson { get; set; } = "{}";
    public DateTimeOffset UpdatedAt { get; set; }
    public uint Xmin { get; set; }
}

internal sealed class LineOwnerEntity
{
    public string LineId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public string OwnerInstanceId { get; set; } = string.Empty;
    public DateTimeOffset HeartbeatAt { get; set; }
}

internal sealed class XrayOperationEntity
{
    public string OperationId { get; set; } = string.Empty;
    public string LineId { get; set; } = string.Empty;
    public string TransitId { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public long DeviceEpoch { get; set; }
    public long LineOwnerEpoch { get; set; }
    public string OperationKind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class RegistrationSnapshotEntity
{
    public long Id { get; set; }
    public string LineId { get; set; } = string.Empty;
    public long SourceRevision { get; set; }
    public DateTimeOffset SnapshotAt { get; set; }
    public string PayloadJson { get; set; } = "{}";
}

internal sealed class CustomsStatementEntity
{
    public string StatementId { get; set; } = string.Empty;
    public Guid HandlingCaseId { get; set; }
    public long SourceSequence { get; set; }
    public string Source { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string RequirementId { get; set; } = string.Empty;
    public string EvidenceVersion { get; set; } = string.Empty;
    public int Episode { get; set; }
    public string? SupersedesStatementId { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

internal sealed class CustomsRequirementEntity
{
    public long Id { get; set; }
    public Guid HandlingCaseId { get; set; }
    public string RequirementId { get; set; } = string.Empty;
    public string EvidenceVersion { get; set; } = string.Empty;
    public int Episode { get; set; }
    public bool Active { get; set; }
}

internal sealed class ManualResolutionEntity
{
    public string ResolutionId { get; set; } = string.Empty;
    public Guid HandlingCaseId { get; set; }
    public string ScopeJson { get; set; } = "[]";
    public DateTimeOffset OccurredAt { get; set; }
}

internal sealed class InboxMessageEntity
{
    public long Id { get; set; }
    public string SourceIdentity { get; set; } = string.Empty;
    public string ContractVersion { get; set; } = string.Empty;
    public string MessageId { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public string ResultJson { get; set; } = "{}";
    public DateTimeOffset ReceivedAt { get; set; }
}

internal sealed class PendingEffectEntity
{
    public Guid EffectId { get; set; }
    public string LineId { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public long CommandSequence { get; set; }
    public string PayloadHash { get; set; } = string.Empty;
    public string CommandKind { get; set; } = string.Empty;
    public string? TransitId { get; set; }
    public long ExpectedSnapshotRevision { get; set; }
    public string Status { get; set; } = string.Empty;
    public bool IsPhysical { get; set; }
    public DateTimeOffset? ClaimedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class RuntimeEventEntity
{
    public long Id { get; set; }
    public string LineId { get; set; } = string.Empty;
    public long AggregateRevision { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Payload { get; set; } = "{}";
    public DateTimeOffset OccurredAt { get; set; }
}
