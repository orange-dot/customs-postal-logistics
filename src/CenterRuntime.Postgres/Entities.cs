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
    public string ContractProfileId { get; set; } = "synthetic-integrated-line-v2";
    public int ContractProfileVersion { get; set; } = 2;
    public string ContractProfileDigest { get; set; } = "713f95d6dd6aa32d6c4ade026906ea61f9d47473812d0641663d840b55bd2da0";
    public DateTimeOffset? ClaimedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class CenterProfileEntity
{
    public string CenterProfileId { get; set; } = string.Empty;
    public string TopologyDigest { get; set; } = string.Empty;
    public ushort ExceptionPort { get; set; }
    public DateTimeOffset ReviewedAt { get; set; }
}

internal sealed class CenterProfilePortEntity
{
    public string CenterProfileId { get; set; } = string.Empty;
    public string TopologyDigest { get; set; } = string.Empty;
    public ushort PhysicalPort { get; set; }
}

internal sealed class SortPlanEntity
{
    public string CenterProfileId { get; set; } = string.Empty;
    public string TopologyDigest { get; set; } = string.Empty;
    public string PlanId { get; set; } = string.Empty;
    public string PlanVersion { get; set; } = string.Empty;
    public string Checksum { get; set; } = string.Empty;
    public int SchemaVersion { get; set; }
    public DateTimeOffset EffectiveFrom { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset ImportedAt { get; set; }
}

internal sealed class SortPlanEntryEntity
{
    public long Id { get; set; }
    public string CenterProfileId { get; set; } = string.Empty;
    public string TopologyDigest { get; set; } = string.Empty;
    public string PlanId { get; set; } = string.Empty;
    public string PlanVersion { get; set; } = string.Empty;
    public string RoutingCode { get; set; } = string.Empty;
    public string LogicalDestination { get; set; } = string.Empty;
    public ushort PhysicalPort { get; set; }
}

internal sealed class SortPlanStatusEventEntity
{
    public long Id { get; set; }
    public string CenterProfileId { get; set; } = string.Empty;
    public string PlanId { get; set; } = string.Empty;
    public string PlanVersion { get; set; } = string.Empty;
    public string Checksum { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; }
}

internal sealed class PostalSortCaseEntity
{
    public Guid PostalSortCaseId { get; set; }
    public string LineId { get; set; } = string.Empty;
    public Guid HandlingCaseId { get; set; }
    public string TransitId { get; set; } = string.Empty;
    public string PostalIdentifierScheme { get; set; } = string.Empty;
    public string PostalIdentifierValue { get; set; } = string.Empty;
    public Guid RouteIntentId { get; set; }
    public string RecognitionOutcome { get; set; } = string.Empty;
    public string ExceptionReason { get; set; } = string.Empty;
    public string RouteProgress { get; set; } = string.Empty;
    public string PhysicalOutcome { get; set; } = string.Empty;
    public string? PinnedCenterProfileId { get; set; }
    public string? PinnedPlanId { get; set; }
    public string? PinnedPlanVersion { get; set; }
    public string? PinnedPlanChecksum { get; set; }
    public string? PinnedPlanStatus { get; set; }
    public string? PinnedTopologyDigest { get; set; }
    public DateTimeOffset? PinnedEffectiveFrom { get; set; }
    public DateTimeOffset? PinnedExpiresAt { get; set; }
    public string? PinnedRoutingCode { get; set; }
    public string? LogicalDestination { get; set; }
    public ushort? ExpectedPort { get; set; }
    public ushort? ObservedPort { get; set; }
    public bool IsExceptionRoute { get; set; }
    public bool ActiveRestriction { get; set; }
    public bool ControllerSlotOccupied { get; set; }
    public ulong PostalDeviceEpoch { get; set; }
    public ulong LastPostalSourceSequence { get; set; }
    public long AggregateRevision { get; set; }
    public long SourceLineRevision { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public uint Xmin { get; set; }
}

internal sealed class PostalRecognitionHistoryEntity
{
    public long Id { get; set; }
    public Guid PostalSortCaseId { get; set; }
    public Guid ObservationId { get; set; }
    public string Outcome { get; set; } = string.Empty;
    public string ExceptionReason { get; set; } = string.Empty;
    public ulong PostalDeviceEpoch { get; set; }
    public ulong SourceSequence { get; set; }
    public DateTimeOffset SourceTime { get; set; }
    public string PayloadJson { get; set; } = "{}";
}

internal sealed class PostalControlEpisodeEntity
{
    public long Id { get; set; }
    public Guid PostalSortCaseId { get; set; }
    public int Episode { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public bool RetrievalRequired { get; set; }
    public DateTimeOffset OpenedAt { get; set; }
}

internal sealed class PostalOperationEntity
{
    public string OperationId { get; set; } = string.Empty;
    public Guid PostalSortCaseId { get; set; }
    public Guid RouteIntentId { get; set; }
    public string OperationKind { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public long OwnerEpoch { get; set; }
    public ulong PostalDeviceEpoch { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class PostalOperationEventEntity
{
    public long Id { get; set; }
    public string OperationId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string Detail { get; set; } = string.Empty;
    public ulong PostalDeviceEpoch { get; set; }
    public ulong SourceSequence { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
}

internal sealed class PostalCausalInboxEntity
{
    public long Id { get; set; }
    public string MessageId { get; set; } = string.Empty;
    public string CanonicalHash { get; set; } = string.Empty;
    public string MessageKind { get; set; } = string.Empty;
    public long SourceAggregateRevision { get; set; }
    public Guid PostalSortCaseId { get; set; }
    public Guid RouteIntentId { get; set; }
    public long CausalPredecessorRevision { get; set; }
    public string ResultJson { get; set; } = "{}";
    public DateTimeOffset ReceivedAt { get; set; }
}

internal sealed class PostalCausalOutboxEntity
{
    public long Id { get; set; }
    public string MessageId { get; set; } = string.Empty;
    public string CanonicalHash { get; set; } = string.Empty;
    public string MessageKind { get; set; } = string.Empty;
    public Guid PostalSortCaseId { get; set; }
    public Guid RouteIntentId { get; set; }
    public long SourceAggregateRevision { get; set; }
    public long CausalPredecessorRevision { get; set; }
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? DispatchedAt { get; set; }
}

internal sealed class PostalPhysicalEffectEntity
{
    public Guid EffectId { get; set; }
    public string LineId { get; set; } = string.Empty;
    public Guid PostalSortCaseId { get; set; }
    public Guid RouteIntentId { get; set; }
    public Guid HandlingCaseId { get; set; }
    public string TransitId { get; set; } = string.Empty;
    public long CaseRevision { get; set; }
    public long OwnerEpoch { get; set; }
    public long CommandSequence { get; set; }
    public string EffectHash { get; set; } = string.Empty;
    public string PayloadHash { get; set; } = string.Empty;
    public string ContractProfileId { get; set; } = string.Empty;
    public int ContractProfileVersion { get; set; }
    public string ContractProfileDigest { get; set; } = string.Empty;
    public long ExpectedSnapshotRevision { get; set; }
    public ushort ExpectedPort { get; set; }
    public bool IsExceptionRoute { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset? ClaimedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class PostalEventHistoryEntity
{
    public long Id { get; set; }
    public Guid PostalSortCaseId { get; set; }
    public long AggregateRevision { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string PayloadJson { get; set; } = "{}";
    public DateTimeOffset OccurredAt { get; set; }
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
