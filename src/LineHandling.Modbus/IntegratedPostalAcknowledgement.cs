using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Modbus;

public sealed record IntegratedPostalAcknowledgement(
    long OwnerEpoch,
    long CommandSequence,
    ulong EffectHash,
    ulong PayloadHash,
    LinePostalDestination AcceptedDestination,
    IntegratedV3AcknowledgementStatus Status,
    bool CommandSeen);
