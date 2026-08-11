using System.Collections.Immutable;
using CustomsPostalLogistics.Xray.Contracts;

namespace CustomsPostalLogistics.Xray.Runtime;

public sealed record XrayCorrelationState(
    XrayCorrelation Correlation,
    bool AcquisitionAccepted,
    bool Displayed,
    XrayEvidenceReference? StationEvidence,
    bool Cleared,
    ImmutableArray<MatrixDecisionReceived> MatrixDecisions,
    ImmutableArray<MatrixEvidenceReceived> MatrixEvidence,
    ImmutableHashSet<MatrixMessageId> ProcessedMatrixMessages);
