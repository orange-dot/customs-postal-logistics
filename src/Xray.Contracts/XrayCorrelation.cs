using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayCorrelation(
    XrayCorrelationId Id,
    TransitId TransitId,
    long LineStateVersion,
    HandlingCaseId? HandlingCaseId,
    PostalItemIdentifier? PostalItemIdentifier,
    XrayStudyReference StudyReference);
