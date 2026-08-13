using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;

namespace CenterRuntime.Postgres;

public sealed record ResolvedPostalPlan(
    PinnedSortPlanSnapshot? PinnedPlan,
    PhysicalSortPort ExceptionPort,
    string TopologyDigest,
    string ReadinessCode);
