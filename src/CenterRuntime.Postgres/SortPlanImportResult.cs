namespace CenterRuntime.Postgres;

public sealed record SortPlanImportResult(SortPlanImportDisposition Disposition, string Checksum, string Detail);
