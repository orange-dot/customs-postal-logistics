using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record MovementIntent(
    MovementIntentId IntentId,
    TransitId TransitId,
    LineDestination Destination,
    CorrelationId CorrelationId,
    DateTimeOffset RequestedAt);
