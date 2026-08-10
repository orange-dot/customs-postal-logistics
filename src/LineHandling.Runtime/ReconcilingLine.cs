using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed record ReconcilingLine(
    MovementIntent? InterruptedIntent,
    FieldStateSnapshot? LastSnapshot,
    string Reason,
    long NextCommandSequence);
