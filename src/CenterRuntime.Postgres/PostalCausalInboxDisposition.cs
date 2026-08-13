namespace CenterRuntime.Postgres;

public enum PostalCausalInboxDisposition
{
    Accepted,
    Replay,
    Conflict,
    CaseNotFound,
    StalePredecessor,
    InconsistentCausality,
}
