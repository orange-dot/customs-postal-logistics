using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayCorrelation(
    XrayCorrelationId Id,
    TransitId TransitId,
    long LineStateVersion,
    HandlingCaseId? HandlingCaseId,
    PostalItemIdentifier? PostalItemIdentifier,
    XrayStudyReference StudyReference);
