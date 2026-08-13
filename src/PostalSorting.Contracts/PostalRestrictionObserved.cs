namespace CustomsPostalLogistics.PostalSorting.Contracts;

public sealed record PostalRestrictionObserved(
    string MessageId,
    string CanonicalHash,
    long SourceAggregateRevision,
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    long CausalPredecessorRevision,
    string RestrictionCode);
