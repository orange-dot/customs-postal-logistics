using System.Text.Json;

namespace Slice4Evidence;

internal sealed record Slice4Scenario(
    string ScenarioId,
    string VariantId,
    string SchemaVersion,
    int MaxSimulationTimeMs,
    Slice4HandlingCase[] HandlingCases,
    Slice4InputEvent[] Events,
    string? CrashCutPoint,
    JsonElement ExpectedProjection,
    string[] ExpectedInvariants);

internal sealed record Slice4HandlingCase(
    Guid HandlingCaseId,
    string TransitId,
    string PostalScheme,
    string PostalValue);

internal sealed record Slice4InputEvent(
    int AtMs,
    string Kind,
    string MessageId,
    int? CaseRef,
    long? SourceSequence,
    string? Value);

internal sealed record Slice4ObservedEvent(
    long Sequence,
    int SimulationTimeMs,
    string Component,
    string Kind,
    string MessageId,
    string? TransitId,
    long AggregateRevision,
    object Payload);

internal sealed record Slice4ObservedProjection(
    string[] Outcomes,
    string[] ActiveRequirements,
    string CustomsHistoryHead,
    string XrayStatus,
    string Dp2Decision,
    string[] PhysicalConfirmations);

internal sealed record Slice4InvariantVerdict(
    string Name,
    string Status,
    long? EvidenceSequence,
    string Detail);

internal sealed record Slice4ExecutionMetrics(
    int TimelineEventCount,
    int HandlingCaseCount,
    int PhysicalConfirmationCount,
    int BlindResendCount,
    int PrematureReleaseCount,
    int DurableCommitCount,
    int InboxReplayCount);

internal sealed record Slice4ExecutionResult(
    Slice4ObservedProjection Projection,
    Slice4ObservedEvent[] Timeline,
    Slice4InvariantVerdict[] Verdicts,
    Slice4ExecutionMetrics Metrics);
