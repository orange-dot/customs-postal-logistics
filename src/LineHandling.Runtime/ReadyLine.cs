using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed record ReadyLine(FieldStateSnapshot Snapshot, long NextCommandSequence);
