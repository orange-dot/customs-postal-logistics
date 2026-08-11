namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record MatrixEvidenceReceived(
    MatrixMessageId MessageId,
    XrayCorrelationId? CorrelationId,
    XrayStudyReference? StudyReference,
    XrayEvidenceReference EvidenceReference,
    DateTimeOffset SourceTime);
