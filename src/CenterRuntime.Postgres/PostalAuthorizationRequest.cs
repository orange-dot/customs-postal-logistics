using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CenterRuntime.Postgres;

public sealed record PostalAuthorizationRequest(
    string LineId,
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    Guid EffectId,
    long ExpectedOwnerEpoch,
    long ExpectedLineRevision,
    long ExpectedCaseRevision,
    string CurrentTopologyDigest,
    DateTimeOffset At);
