using CustomsPostalLogistics.PostalSorting.Runtime;

namespace CenterRuntime.Postgres;

public sealed record PostalAuthorizationResult(
    PostalAuthorizationDisposition Disposition,
    long LineRevision,
    long CaseRevision,
    PostalPhysicalEffect? ClaimedEffect);
