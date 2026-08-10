namespace CustomsPostalLogistics.LineHandling.Runtime;

public union LineState(
    UninitializedLine,
    ReadyLine,
    ExecutingMovement,
    ReconcilingLine,
    StoppedLine);
