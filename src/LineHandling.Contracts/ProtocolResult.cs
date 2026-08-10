namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record ProtocolResult(
    long CommandSequence,
    FieldWriteOutcome Outcome,
    DateTimeOffset CompletedAt);
