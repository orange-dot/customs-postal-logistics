namespace CustomsPostalLogistics.LineHandling.Contracts;

public union ReadFieldStateOutcome(
    FieldStateRead,
    FieldStateTimedOut,
    FieldStateDisconnected,
    FieldStateInvalidResponse);
