namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record FieldObservation(
    SignalId Signal,
    FieldValue Value,
    ObservationQuality Quality,
    ConnectionState Connection,
    long Sequence,
    DateTimeOffset ObservedAt);
