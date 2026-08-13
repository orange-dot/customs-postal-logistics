namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record LinePostalEffect(
    Guid EffectId,
    string PayloadHash,
    long OwnerEpoch,
    long CommandSequence,
    LinePostalDestination Destination,
    bool Claimed);
