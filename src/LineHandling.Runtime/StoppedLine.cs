using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed record StoppedLine(
    MovementIntent? InterruptedIntent,
    FieldStateSnapshot Snapshot,
    string Reason,
    long NextCommandSequence);
