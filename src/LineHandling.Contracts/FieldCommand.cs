namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record FieldCommand(
    SignalId Signal,
    FieldValue RequestedValue,
    long Sequence,
    CorrelationId CorrelationId,
    DateTimeOffset RequestedAt);
