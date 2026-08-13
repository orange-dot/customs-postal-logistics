using System.Collections.Immutable;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using CustomsPostalLogistics.Shared.Contracts;

namespace CenterRuntime.Postgres;

internal static class PostalSortCaseMapper
{
    public static PostalSortCase FromEntity(
        PostalSortCaseEntity row,
        IReadOnlyList<PostalRecognitionHistoryEntity> history,
        IReadOnlyList<PostalControlEpisodeEntity> episodes) => new(
        new PostalSortCaseId(row.PostalSortCaseId),
        new HandlingCaseId(row.HandlingCaseId),
        new TransitId(row.TransitId),
        new PostalItemIdentifier(row.PostalIdentifierScheme, row.PostalIdentifierValue),
        new RouteIntentId(row.RouteIntentId),
        Enum.Parse<RecognitionOutcome>(row.RecognitionOutcome),
        Enum.Parse<ExceptionReason>(row.ExceptionReason),
        Enum.Parse<RouteProgress>(row.RouteProgress),
        Enum.Parse<PostalPhysicalOutcome>(row.PhysicalOutcome),
        ToPinnedPlan(row),
        row.LogicalDestination is null ? null : new LogicalSortDestination(row.LogicalDestination),
        row.ExpectedPort is null ? null : new PhysicalSortPort(row.ExpectedPort.Value),
        row.ObservedPort is null ? null : new PhysicalSortPort(row.ObservedPort.Value),
        row.IsExceptionRoute,
        row.ActiveRestriction,
        row.ControllerSlotOccupied,
        row.PostalDeviceEpoch,
        row.LastPostalSourceSequence,
        row.AggregateRevision,
        row.SourceLineRevision,
        history.OrderBy(item => item.Id).Select(item => new RecognitionHistoryItem(
            new ReadObservationId(item.ObservationId),
            Enum.Parse<RecognitionOutcome>(item.Outcome),
            Enum.Parse<ExceptionReason>(item.ExceptionReason),
            item.PostalDeviceEpoch,
            item.SourceSequence,
            item.SourceTime)).ToImmutableArray(),
        episodes.OrderBy(item => item.Episode).Select(item => new ControlEpisode(
            item.Episode,
            item.Kind,
            item.Reason,
            item.OpenedAt,
            item.RetrievalRequired)).ToImmutableArray());

    public static PostalSortCaseEntity NewEntity(string lineId, PostalSortCase value, DateTimeOffset at)
    {
        var row = new PostalSortCaseEntity
        {
            PostalSortCaseId = value.Id.Value,
            LineId = lineId,
            HandlingCaseId = value.HandlingCaseId.Value,
            TransitId = value.TransitId.Value,
            PostalIdentifierScheme = value.PostalIdentifier.Scheme,
            PostalIdentifierValue = value.PostalIdentifier.Value,
            RouteIntentId = value.RouteIntentId.Value,
            CreatedAt = at,
        };
        Apply(row, value, at);
        return row;
    }

    public static void Apply(PostalSortCaseEntity row, PostalSortCase value, DateTimeOffset at)
    {
        row.RecognitionOutcome = value.RecognitionOutcome.ToString();
        row.ExceptionReason = value.ExceptionReason.ToString();
        row.RouteProgress = value.RouteProgress.ToString();
        row.PhysicalOutcome = value.PhysicalOutcome.ToString();
        row.PinnedCenterProfileId = value.PinnedPlan?.CenterProfileId;
        row.PinnedPlanId = value.PinnedPlan?.PlanId.Value;
        row.PinnedPlanVersion = value.PinnedPlan?.PlanVersion.Value;
        row.PinnedPlanChecksum = value.PinnedPlan?.Checksum;
        row.PinnedPlanStatus = value.PinnedPlan?.Status.ToString();
        row.PinnedTopologyDigest = value.PinnedPlan?.TopologyDigest;
        row.PinnedEffectiveFrom = value.PinnedPlan?.EffectiveFrom;
        row.PinnedExpiresAt = value.PinnedPlan?.ExpiresAt;
        row.PinnedRoutingCode = value.PinnedPlan?.RoutingCode.Value;
        row.LogicalDestination = value.LogicalDestination?.Value;
        row.ExpectedPort = value.ExpectedPort?.Value;
        row.ObservedPort = value.ObservedPort?.Value;
        row.IsExceptionRoute = value.IsExceptionRoute;
        row.ActiveRestriction = value.ActiveRestriction;
        row.ControllerSlotOccupied = value.ControllerSlotOccupied;
        row.PostalDeviceEpoch = value.PostalDeviceEpoch;
        row.LastPostalSourceSequence = value.LastPostalSourceSequence;
        row.AggregateRevision = value.AggregateRevision;
        row.SourceLineRevision = value.SourceLineRevision;
        row.UpdatedAt = at;
    }

    private static PinnedSortPlanSnapshot? ToPinnedPlan(PostalSortCaseEntity row)
    {
        if (row.PinnedCenterProfileId is null || row.PinnedPlanId is null ||
            row.PinnedPlanVersion is null || row.PinnedPlanChecksum is null ||
            row.PinnedPlanStatus is null || row.PinnedTopologyDigest is null ||
            row.PinnedEffectiveFrom is null || row.PinnedExpiresAt is null || row.PinnedRoutingCode is null ||
            row.LogicalDestination is null || row.ExpectedPort is null)
        {
            return null;
        }
        return new PinnedSortPlanSnapshot(
            row.PinnedCenterProfileId,
            row.PinnedTopologyDigest,
            new SortPlanId(row.PinnedPlanId),
            new SortPlanVersion(row.PinnedPlanVersion),
            row.PinnedPlanChecksum,
            row.PinnedEffectiveFrom.Value,
            row.PinnedExpiresAt.Value,
            Enum.Parse<SortPlanStatus>(row.PinnedPlanStatus),
            new PostalRoutingCode(row.PinnedRoutingCode),
            new LogicalSortDestination(row.LogicalDestination),
            new PhysicalSortPort(row.ExpectedPort.Value));
    }
}
