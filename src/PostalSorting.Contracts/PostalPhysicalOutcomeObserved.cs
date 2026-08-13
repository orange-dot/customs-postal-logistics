namespace CustomsPostalLogistics.PostalSorting.Contracts;

public sealed record PostalPhysicalOutcomeObserved(
    string MessageId,
    string CanonicalHash,
    long SourceAggregateRevision,
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    long CausalPredecessorRevision,
    PostalPhysicalOutcome Outcome);
