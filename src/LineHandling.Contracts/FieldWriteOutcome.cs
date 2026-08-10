namespace CustomsPostalLogistics.LineHandling.Contracts;

public union FieldWriteOutcome(
    FieldWriteAccepted,
    FieldWriteRejected,
    FieldWriteTimedOut,
    FieldWriteDisconnected,
    FieldWriteInvalidResponse);
