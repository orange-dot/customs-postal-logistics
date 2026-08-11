namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayAcquisitionAccepted(
    XrayCorrelationId CorrelationId,
    XrayStudyReference StudyReference,
    DateTimeOffset ObservedAt);
