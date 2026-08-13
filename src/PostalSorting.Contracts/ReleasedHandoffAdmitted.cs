namespace CustomsPostalLogistics.PostalSorting.Contracts;

public sealed record ReleasedHandoffAdmitted(
    string MessageId,
    string CanonicalHash,
    long SourceAggregateRevision,
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    long CausalPredecessorRevision);
