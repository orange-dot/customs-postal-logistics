namespace CustomsPostalLogistics.PostalSorting.Contracts;

public sealed record PostalRouteEffectRequested(
    string MessageId,
    string CanonicalHash,
    long SourceAggregateRevision,
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    long CausalPredecessorRevision,
    PhysicalSortPort ExpectedPort,
    bool IsExceptionRoute);
