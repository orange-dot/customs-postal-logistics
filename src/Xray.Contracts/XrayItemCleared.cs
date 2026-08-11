namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayItemCleared(
    XrayCorrelationId CorrelationId,
    DateTimeOffset ObservedAt);
