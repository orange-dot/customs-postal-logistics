namespace CustomsPostalLogistics.Xray.Contracts;

public union ReadMatrixMessageOutcome(
    MatrixMessageRead,
    MatrixMessageReadTimedOut,
    MatrixMessageDisconnected,
    MatrixMessageInvalidFrame,
    MatrixMessageUnsupportedKind);
