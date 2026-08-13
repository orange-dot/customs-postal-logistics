using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PinnedSortPlanSnapshot(
    string CenterProfileId,
    string TopologyDigest,
    SortPlanId PlanId,
    SortPlanVersion PlanVersion,
    string Checksum,
    DateTimeOffset EffectiveFrom,
    DateTimeOffset ExpiresAt,
    SortPlanStatus Status,
    PostalRoutingCode RoutingCode,
    LogicalSortDestination LogicalDestination,
    PhysicalSortPort PhysicalPort);
