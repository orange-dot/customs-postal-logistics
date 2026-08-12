using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.Shared.Contracts;
using CustomsPostalLogistics.Xray.Contracts;
using CustomsPostalLogistics.Xray.Runtime;

namespace XrayChecks;

internal static class CorrelationChecks
{
    private static readonly DateTimeOffset Now = new(2026, 8, 11, 10, 0, 0, TimeSpan.Zero);

    internal static void Run()
    {
        RejectsReorderedAndMismatchedStationEvents();
        PreservesSeparateEvidenceDecisionAndClearFacts();
        PreservesDecisionTransitionsAndDeduplicatesByMessageIdentity();
        RejectsUncorrelatedMatrixInputAndDefaultUnions();
    }

    private static void RejectsReorderedAndMismatchedStationEvents()
    {
        var state = XrayCorrelationControl.Start(Correlation());
        var beforeAcquisition = Rejected(XrayCorrelationControl.Apply(
            state,
            new XrayItemDisplayed(state.Correlation.Id, Now)));
        Check.True(beforeAcquisition.Code == "display-before-acquisition", "display before acquisition was not rejected");

        var wrong = Rejected(XrayCorrelationControl.Apply(
            state,
            new XrayAcquisitionAccepted(
                new XrayCorrelationId(Guid.Parse("aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa")),
                state.Correlation.StudyReference,
                Now)));
        Check.True(wrong.Code == "acquisition-correlation-mismatch", "wrong acquisition identity was not rejected");
    }

    private static void PreservesSeparateEvidenceDecisionAndClearFacts()
    {
        var state = XrayCorrelationControl.Start(Correlation());
        state = Applied(XrayCorrelationControl.Apply(
            state,
            new XrayAcquisitionAccepted(state.Correlation.Id, state.Correlation.StudyReference, Now))).State;
        state = Applied(XrayCorrelationControl.Apply(
            state,
            new XrayItemDisplayed(state.Correlation.Id, Now))).State;
        state = Applied(XrayCorrelationControl.Apply(
            state,
            new XrayEvidenceAvailable(
                state.Correlation.Id,
                new XrayEvidenceReference("synthetic-station-evidence-001"),
                Now))).State;
        state = Applied(XrayCorrelationControl.Apply(
            state,
            new XrayItemCleared(state.Correlation.Id, Now))).State;

        Check.True(state.AcquisitionAccepted && state.Displayed && state.Cleared, "station lifecycle was not retained");
        Check.True(state.StationEvidence is not null, "station evidence was not retained");
        Check.True(state.MatrixDecisions.IsEmpty, "clear manufactured a Matrix decision");
        Check.True(state.MatrixEvidence.IsEmpty, "station evidence manufactured Matrix evidence");
    }

    private static void PreservesDecisionTransitionsAndDeduplicatesByMessageIdentity()
    {
        var state = AcquiredState();
        var positive = new MatrixDecisionReceived(
            new MatrixMessageId("matrix-synthetic-decision-001"),
            state.Correlation.Id,
            state.Correlation.StudyReference,
            MatrixDecisionCode.AdvisoryPositive,
            Now);
        state = Applied(XrayCorrelationControl.Apply(state, positive)).State;
        var restrictive = new MatrixDecisionReceived(
            new MatrixMessageId("matrix-synthetic-decision-002"),
            state.Correlation.Id,
            state.Correlation.StudyReference,
            MatrixDecisionCode.Restrictive,
            Now.AddSeconds(1));
        state = Applied(XrayCorrelationControl.Apply(state, restrictive)).State;

        Check.True(state.MatrixDecisions.Length == 2, "later restrictive decision erased the earlier transition");
        Check.True(
            state.MatrixDecisions[0].Decision == MatrixDecisionCode.AdvisoryPositive &&
            state.MatrixDecisions[1].Decision == MatrixDecisionCode.Restrictive,
            "Matrix decision order was not retained");

        var duplicate = Duplicate(XrayCorrelationControl.Apply(state, restrictive));
        Check.True(duplicate.State.MatrixDecisions.Length == 2, "duplicate Matrix message changed decision history");
    }

    private static void RejectsUncorrelatedMatrixInputAndDefaultUnions()
    {
        var state = AcquiredState();
        var messageId = new MatrixMessageId("matrix-synthetic-evidence-uncorrelated");
        var rejected = Rejected(XrayCorrelationControl.Apply(
            state,
            new MatrixEvidenceReceived(
                messageId,
                null,
                state.Correlation.StudyReference,
                new XrayEvidenceReference("synthetic-matrix-evidence-uncorrelated"),
                Now)));
        Check.True(rejected.Code == "matrix-evidence-correlation-mismatch", "uncorrelated evidence was not rejected");
        Check.True(rejected.State.ProcessedMatrixMessages.Contains(messageId), "rejected message identity was not retained for deduplication");

        var missingIdentity = Rejected(XrayCorrelationControl.Apply(
            state,
            new MatrixDecisionReceived(
                new MatrixMessageId(""),
                state.Correlation.Id,
                state.Correlation.StudyReference,
                MatrixDecisionCode.ReviewRequired,
                Now)));
        Check.True(missingIdentity.Code == "matrix-message-identity-missing", "empty Matrix message identity was accepted");

        MatrixMessage emptyMatrix = default;
        XrayEquipmentMessage emptyEquipment = default;
        Check.True(
            Rejected(XrayCorrelationControl.Apply(state, emptyMatrix)).Code == "invalid-default-matrix-message",
            "default Matrix union did not fail closed");
        Check.True(
            Rejected(XrayCorrelationControl.Apply(state, emptyEquipment)).Code == "invalid-default-equipment-message",
            "default equipment union did not fail closed");
    }

    private static XrayCorrelationState AcquiredState()
    {
        var state = XrayCorrelationControl.Start(Correlation());
        return Applied(XrayCorrelationControl.Apply(
            state,
            new XrayAcquisitionAccepted(state.Correlation.Id, state.Correlation.StudyReference, Now))).State;
    }

    private static XrayCorrelation Correlation() => new(
        new XrayCorrelationId(Guid.Parse("11111111-1111-1111-1111-111111111111")),
        new TransitId("transit-synthetic-xray-001"),
        7,
        new HandlingCaseId(Guid.Parse("33333333-3333-3333-3333-333333333333")),
        new PostalItemIdentifier("synthetic", "item-synthetic-xray-001"),
        new XrayStudyReference("study-synthetic-001"));

    private static XrayInputApplied Applied(ApplyXrayInputOutcome outcome) => outcome switch
    {
        XrayInputApplied applied => applied,
        XrayInputDuplicate duplicate => throw new InvalidOperationException($"expected applied, got duplicate:{duplicate.Code}"),
        XrayInputRejected rejected => throw new InvalidOperationException($"expected applied, got rejected:{rejected.Code}"),
        null => throw new InvalidOperationException("expected applied, got null"),
    };

    private static XrayInputRejected Rejected(ApplyXrayInputOutcome outcome) => outcome switch
    {
        XrayInputRejected rejected => rejected,
        XrayInputApplied => throw new InvalidOperationException("expected rejected, got applied"),
        XrayInputDuplicate duplicate => throw new InvalidOperationException($"expected rejected, got duplicate:{duplicate.Code}"),
        null => throw new InvalidOperationException("expected rejected, got null"),
    };

    private static XrayInputDuplicate Duplicate(ApplyXrayInputOutcome outcome) => outcome switch
    {
        XrayInputDuplicate duplicate => duplicate,
        XrayInputApplied => throw new InvalidOperationException("expected duplicate, got applied"),
        XrayInputRejected rejected => throw new InvalidOperationException($"expected duplicate, got rejected:{rejected.Code}"),
        null => throw new InvalidOperationException("expected duplicate, got null"),
    };
}
