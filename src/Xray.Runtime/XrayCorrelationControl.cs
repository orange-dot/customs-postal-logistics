using System.Collections.Immutable;
using CustomsPostalLogistics.Xray.Contracts;

namespace CustomsPostalLogistics.Xray.Runtime;

public static class XrayCorrelationControl
{
    public static XrayCorrelationState Start(XrayCorrelation correlation)
    {
        ArgumentNullException.ThrowIfNull(correlation);
        if (correlation.Id.Value == Guid.Empty ||
            string.IsNullOrWhiteSpace(correlation.TransitId.Value) ||
            correlation.LineStateVersion < 0 ||
            string.IsNullOrWhiteSpace(correlation.StudyReference.Value))
        {
            throw new ArgumentException("X-ray correlation contains an invalid identity or version.", nameof(correlation));
        }
        if (correlation.HandlingCaseId is { Value: var handlingCase } && handlingCase == Guid.Empty)
        {
            throw new ArgumentException("Handling case identity cannot be empty.", nameof(correlation));
        }
        if (correlation.PostalItemIdentifier is { } postal &&
            (string.IsNullOrWhiteSpace(postal.Scheme) || string.IsNullOrWhiteSpace(postal.Value)))
        {
            throw new ArgumentException("Postal identity requires a scheme and value.", nameof(correlation));
        }

        return new XrayCorrelationState(
            correlation,
            AcquisitionAccepted: false,
            Displayed: false,
            StationEvidence: null,
            Cleared: false,
            MatrixDecisions: [],
            MatrixEvidence: [],
            ProcessedMatrixMessages: ImmutableHashSet<MatrixMessageId>.Empty);
    }

    public static ApplyXrayInputOutcome Apply(
        XrayCorrelationState state,
        XrayEquipmentMessage message) => message switch
    {
        XrayStationReady => Rejected(state, "station-ready-is-not-correlated"),
        XrayAcquisitionAccepted(var correlationId, var studyReference, _) =>
            ApplyAcquisition(state, correlationId, studyReference),
        XrayItemDisplayed(var correlationId, _) => ApplyDisplay(state, correlationId),
        XrayEvidenceAvailable(var correlationId, var evidenceReference, _) =>
            ApplyStationEvidence(state, correlationId, evidenceReference),
        XrayItemCleared(var correlationId, _) => ApplyClear(state, correlationId),
        XrayDeviceBusy => Rejected(state, "station-busy"),
        XrayDeviceFaulted(var code, _) => Rejected(state, $"station-fault:{code}"),
        null => Rejected(state, "invalid-default-equipment-message"),
    };

    public static ApplyXrayInputOutcome Apply(
        XrayCorrelationState state,
        MatrixMessage message) => message switch
    {
        MatrixDecisionReceived decision => ApplyDecision(state, decision),
        MatrixEvidenceReceived evidence => ApplyMatrixEvidence(state, evidence),
        null => Rejected(state, "invalid-default-matrix-message"),
    };

    private static ApplyXrayInputOutcome ApplyAcquisition(
        XrayCorrelationState state,
        XrayCorrelationId correlationId,
        XrayStudyReference studyReference)
    {
        if (!Matches(state, correlationId, studyReference))
        {
            return Rejected(state, "acquisition-correlation-mismatch");
        }
        return state.AcquisitionAccepted
            ? Duplicate(state, "duplicate-acquisition")
            : Applied(state with { AcquisitionAccepted = true });
    }

    private static ApplyXrayInputOutcome ApplyDisplay(
        XrayCorrelationState state,
        XrayCorrelationId correlationId)
    {
        if (state.Correlation.Id != correlationId)
        {
            return Rejected(state, "display-correlation-mismatch");
        }
        if (!state.AcquisitionAccepted)
        {
            return Rejected(state, "display-before-acquisition");
        }
        return state.Displayed
            ? Duplicate(state, "duplicate-display")
            : Applied(state with { Displayed = true });
    }

    private static ApplyXrayInputOutcome ApplyStationEvidence(
        XrayCorrelationState state,
        XrayCorrelationId correlationId,
        XrayEvidenceReference evidenceReference)
    {
        if (state.Correlation.Id != correlationId)
        {
            return Rejected(state, "station-evidence-correlation-mismatch");
        }
        if (!state.Displayed)
        {
            return Rejected(state, "station-evidence-before-display");
        }
        if (state.StationEvidence is { } current)
        {
            return current == evidenceReference
                ? Duplicate(state, "duplicate-station-evidence")
                : Rejected(state, "conflicting-station-evidence");
        }
        if (string.IsNullOrWhiteSpace(evidenceReference.Value))
        {
            return Rejected(state, "empty-station-evidence-reference");
        }
        return Applied(state with { StationEvidence = evidenceReference });
    }

    private static ApplyXrayInputOutcome ApplyClear(
        XrayCorrelationState state,
        XrayCorrelationId correlationId)
    {
        if (state.Correlation.Id != correlationId)
        {
            return Rejected(state, "clear-correlation-mismatch");
        }
        if (!state.AcquisitionAccepted)
        {
            return Rejected(state, "clear-before-acquisition");
        }
        return state.Cleared
            ? Duplicate(state, "duplicate-clear")
            : Applied(state with { Cleared = true });
    }

    private static ApplyXrayInputOutcome ApplyDecision(
        XrayCorrelationState state,
        MatrixDecisionReceived decision)
    {
        if (string.IsNullOrWhiteSpace(decision.MessageId.Value))
        {
            return Rejected(state, "matrix-message-identity-missing");
        }
        if (AlreadyProcessed(state, decision.MessageId))
        {
            return Duplicate(state, "duplicate-matrix-message");
        }
        var received = MarkProcessed(state, decision.MessageId);
        if (!Matches(received, decision.CorrelationId, decision.StudyReference))
        {
            return Rejected(received, "matrix-decision-correlation-mismatch");
        }
        if (!received.AcquisitionAccepted)
        {
            return Rejected(received, "matrix-decision-before-acquisition");
        }
        return Applied(received with { MatrixDecisions = received.MatrixDecisions.Add(decision) });
    }

    private static ApplyXrayInputOutcome ApplyMatrixEvidence(
        XrayCorrelationState state,
        MatrixEvidenceReceived evidence)
    {
        if (string.IsNullOrWhiteSpace(evidence.MessageId.Value))
        {
            return Rejected(state, "matrix-message-identity-missing");
        }
        if (AlreadyProcessed(state, evidence.MessageId))
        {
            return Duplicate(state, "duplicate-matrix-message");
        }
        var received = MarkProcessed(state, evidence.MessageId);
        if (!Matches(received, evidence.CorrelationId, evidence.StudyReference))
        {
            return Rejected(received, "matrix-evidence-correlation-mismatch");
        }
        if (!received.AcquisitionAccepted)
        {
            return Rejected(received, "matrix-evidence-before-acquisition");
        }
        if (string.IsNullOrWhiteSpace(evidence.EvidenceReference.Value))
        {
            return Rejected(received, "empty-matrix-evidence-reference");
        }
        return Applied(received with { MatrixEvidence = received.MatrixEvidence.Add(evidence) });
    }

    private static bool Matches(
        XrayCorrelationState state,
        XrayCorrelationId? correlationId,
        XrayStudyReference? studyReference) =>
        correlationId is { } correlation &&
        studyReference is { } study &&
        state.Correlation.Id == correlation &&
        state.Correlation.StudyReference == study;

    private static bool AlreadyProcessed(XrayCorrelationState state, MatrixMessageId messageId) =>
        !string.IsNullOrWhiteSpace(messageId.Value) && state.ProcessedMatrixMessages.Contains(messageId);

    private static XrayCorrelationState MarkProcessed(
        XrayCorrelationState state,
        MatrixMessageId messageId) => string.IsNullOrWhiteSpace(messageId.Value)
        ? state
        : state with { ProcessedMatrixMessages = state.ProcessedMatrixMessages.Add(messageId) };

    private static XrayInputApplied Applied(XrayCorrelationState state) => new(state);

    private static XrayInputDuplicate Duplicate(XrayCorrelationState state, string code) => new(state, code);

    private static XrayInputRejected Rejected(XrayCorrelationState state, string code) => new(state, code);
}
