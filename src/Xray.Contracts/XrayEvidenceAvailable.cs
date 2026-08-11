namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayEvidenceAvailable(
    XrayCorrelationId CorrelationId,
    XrayEvidenceReference EvidenceReference,
    DateTimeOffset ObservedAt);
