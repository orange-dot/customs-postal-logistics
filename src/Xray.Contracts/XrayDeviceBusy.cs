namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayDeviceBusy(
    XrayCorrelationId? CorrelationId,
    DateTimeOffset ObservedAt);
