using System.Collections.Immutable;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PostalSortCase(
    PostalSortCaseId Id,
    HandlingCaseId HandlingCaseId,
    TransitId TransitId,
    PostalItemIdentifier PostalIdentifier,
    RouteIntentId RouteIntentId,
    RecognitionOutcome RecognitionOutcome,
    ExceptionReason ExceptionReason,
    RouteProgress RouteProgress,
    PostalPhysicalOutcome PhysicalOutcome,
    PinnedSortPlanSnapshot? PinnedPlan,
    LogicalSortDestination? LogicalDestination,
    PhysicalSortPort? ExpectedPort,
    PhysicalSortPort? ObservedPort,
    bool IsExceptionRoute,
    bool ActiveRestriction,
    bool ControllerSlotOccupied,
    ulong PostalDeviceEpoch,
    ulong LastPostalSourceSequence,
    long AggregateRevision,
    long SourceLineRevision,
    ImmutableArray<RecognitionHistoryItem> RecognitionHistory,
    ImmutableArray<ControlEpisode> ControlEpisodes);
