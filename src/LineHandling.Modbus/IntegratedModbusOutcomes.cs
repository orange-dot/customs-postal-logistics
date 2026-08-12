using CustomsPostalLogistics.LineHandling.Runtime;

namespace CustomsPostalLogistics.LineHandling.Modbus;

public union ReadIntegratedSnapshotOutcome(
    IntegratedSnapshotRead,
    IntegratedSnapshotTorn,
    IntegratedCandidateOverflow,
    IntegratedSnapshotTimedOut,
    IntegratedSnapshotDisconnected,
    IntegratedSnapshotInvalid);

public sealed record IntegratedSnapshotRead(CoherentLineSnapshot Snapshot);

public sealed record IntegratedSnapshotTorn;

public sealed record IntegratedCandidateOverflow(int ReportedCount);

public sealed record IntegratedSnapshotTimedOut;

public sealed record IntegratedSnapshotDisconnected;

public sealed record IntegratedSnapshotInvalid(string Code);

public union IntegratedDispatchOutcome(
    IntegratedCommandWritten,
    IntegratedDispatchUncertain,
    IntegratedCommandRejected);

public sealed record IntegratedCommandWritten;

public sealed record IntegratedDispatchUncertain;

public sealed record IntegratedCommandRejected(string Code);

public enum IntegratedCommandKind : ushort
{
    HandoffToXray = 1,
    Dp2Release = 2,
    Dp2Inspection = 3,
    Dp2Hold = 4,
}

public enum IntegratedAcknowledgementStatus : ushort
{
    None = 0,
    Accepted = 1,
    Completed = 2,
    StaleEpoch = 3,
    Conflict = 4,
    Rejected = 5,
}

public sealed record IntegratedCommandAcknowledgement(
    long OwnerEpoch,
    long CommandSequence,
    IntegratedAcknowledgementStatus Status,
    bool CommandSeen);
