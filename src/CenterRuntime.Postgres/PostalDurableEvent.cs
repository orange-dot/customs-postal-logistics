namespace CenterRuntime.Postgres;

public sealed record PostalDurableEvent(
    long Sequence,
    long AggregateRevision,
    string Kind,
    string PayloadJson,
    DateTimeOffset OccurredAt);
