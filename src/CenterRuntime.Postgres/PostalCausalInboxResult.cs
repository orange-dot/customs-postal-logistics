namespace CenterRuntime.Postgres;

public sealed record PostalCausalInboxResult(PostalCausalInboxDisposition Disposition, string ResultJson);
