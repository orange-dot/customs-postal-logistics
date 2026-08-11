namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayItemDisplayed(
    XrayCorrelationId CorrelationId,
    DateTimeOffset ObservedAt);
