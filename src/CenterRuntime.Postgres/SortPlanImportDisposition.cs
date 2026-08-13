namespace CenterRuntime.Postgres;

public enum SortPlanImportDisposition
{
    Imported,
    Idempotent,
    Conflict,
    TopologyMismatch,
    Overlap,
}
