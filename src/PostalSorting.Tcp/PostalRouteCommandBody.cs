using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed record PostalRouteCommandBody(
    PostalSortCaseId PostalSortCaseId,
    RouteIntentId RouteIntentId,
    long CaseRevision,
    PhysicalSortPort PhysicalPort,
    bool ExceptionRoute);
