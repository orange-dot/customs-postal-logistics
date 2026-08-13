using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CenterRuntime.Postgres;

public sealed record PostalCausalMessage(
    string MessageId,
    string CanonicalHash,
    string MessageKind,
    long SourceAggregateRevision,
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    long CausalPredecessorRevision,
    string ResultJson);
