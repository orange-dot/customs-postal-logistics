namespace CustomsPostalLogistics.LineHandling.Runtime;

public union LoadLineSnapshotOutcome(
    LineSnapshotMissing,
    LineSnapshotLoaded,
    LineSnapshotRejected);
