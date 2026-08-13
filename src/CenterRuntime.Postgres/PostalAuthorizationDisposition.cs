namespace CenterRuntime.Postgres;

public enum PostalAuthorizationDisposition
{
    AuthorizedAndClaimed,
    OwnershipLost,
    RevisionConflict,
    ActiveRestriction,
    PlanInvalid,
    EffectInvalid,
    CaseNotFound,
}
