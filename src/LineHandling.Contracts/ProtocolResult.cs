namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record ProtocolResult(
    long CommandSequence,
    CorrelationId CorrelationId,
    FieldWriteOutcome Outcome,
    DateTimeOffset CompletedAt);
