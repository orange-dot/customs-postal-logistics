namespace CustomsPostalLogistics.LineHandling.Contracts;

public union SubmitMovementOutcome(MovementQueued, LineBusy, LineUnavailable);
