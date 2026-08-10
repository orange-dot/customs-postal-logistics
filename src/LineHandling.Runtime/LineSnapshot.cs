using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed record LineSnapshot(
    string SchemaVersion,
    string StateKind,
    MovementIntent? ActiveIntent,
    MovementProgress? Progress,
    long NextCommandSequence,
    ushort? ConnectionEpoch,
    ushort? RestartCount,
    bool EntrySeen,
    bool TrackingSeen,
    bool ExitSeen,
    string? Reason);
