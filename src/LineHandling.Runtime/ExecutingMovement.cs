using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed record ExecutingMovement(
    MovementIntent Intent,
    FieldStateSnapshot LastSnapshot,
    MovementProgress Progress,
    long NextCommandSequence,
    bool EntrySeen,
    bool TrackingSeen,
    bool ExitSeen);
