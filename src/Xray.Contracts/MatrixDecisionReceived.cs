namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record MatrixDecisionReceived(
    MatrixMessageId MessageId,
    XrayCorrelationId? CorrelationId,
    XrayStudyReference? StudyReference,
    MatrixDecisionCode Decision,
    DateTimeOffset SourceTime);
