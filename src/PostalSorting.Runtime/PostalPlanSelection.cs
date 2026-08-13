using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record PostalPlanSelection(
    PinnedSortPlanSnapshot? Plan,
    PhysicalSortPort ExceptionPort,
    string CurrentTopologyDigest,
    DateTimeOffset At);
