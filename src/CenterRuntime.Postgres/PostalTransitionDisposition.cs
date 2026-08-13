namespace CenterRuntime.Postgres;

public enum PostalTransitionDisposition
{
    Committed,
    RevisionConflict,
    NotFound,
}
