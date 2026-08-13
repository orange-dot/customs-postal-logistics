namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record DispatchAuthorization(
    long ExpectedOwnerEpoch,
    long CurrentOwnerEpoch,
    bool LeaseValid,
    long ExpectedCaseRevision,
    bool ActiveRestriction,
    DateTimeOffset At,
    string CurrentTopologyDigest,
    bool PlanPublished);
