using System.Collections.Immutable;

namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record FieldStateSnapshot(
    ImmutableArray<FieldObservation> Observations,
    ushort ConnectionEpoch,
    ushort RestartCount,
    DateTimeOffset ObservedAt)
{
    public FieldObservation Require(SignalId signal)
    {
        foreach (var observation in Observations)
        {
            if (observation.Signal == signal)
            {
                return observation;
            }
        }

        throw new InvalidOperationException($"Required signal {signal.Value} is absent.");
    }
}
