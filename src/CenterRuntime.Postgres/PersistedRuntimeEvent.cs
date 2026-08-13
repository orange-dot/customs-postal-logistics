namespace CenterRuntime.Postgres;

public sealed record PersistedRuntimeEvent(
    long Sequence,
    string LineId,
    long AggregateRevision,
    string Kind,
    string PayloadJson,
    DateTimeOffset OccurredAt);
