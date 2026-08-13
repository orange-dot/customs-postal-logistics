namespace CenterRuntime.Postgres;

public sealed record PostalTransitionResult(PostalTransitionDisposition Disposition, long AggregateRevision);
