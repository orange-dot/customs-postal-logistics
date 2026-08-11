using System.Collections.Immutable;

namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record FieldStateSnapshot(
    ImmutableArray<FieldObservation> Observations,
    ushort ConnectionEpoch,
    ushort RestartCount,
    DateTimeOffset ObservedAt);
