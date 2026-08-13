namespace CenterRuntime.Postgres;

public enum SortPlanRevokeDisposition
{
    Revoked,
    AlreadyRevoked,
    NotFound,
    ChecksumMismatch,
}
