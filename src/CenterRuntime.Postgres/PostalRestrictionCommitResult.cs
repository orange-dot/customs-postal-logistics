namespace CenterRuntime.Postgres;

public sealed record PostalRestrictionCommitResult(
    PostalCausalInboxDisposition Disposition,
    long CaseRevision,
    bool RetrievalRequired,
    int CancelledPendingEffects,
    string Detail);
