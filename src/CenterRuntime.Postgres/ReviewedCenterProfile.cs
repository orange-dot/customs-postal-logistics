using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CenterRuntime.Postgres;

public sealed record ReviewedCenterProfile(
    string CenterProfileId,
    string TopologyDigest,
    PhysicalSortPort ExceptionPort,
    IReadOnlyCollection<PhysicalSortPort> PlannedPorts);
