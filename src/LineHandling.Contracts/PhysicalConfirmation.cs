using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record PhysicalConfirmation(
    ConfirmationId ConfirmationId,
    TransitId TransitId,
    LineDestination ObservedDestination,
    PhysicalEventId PhysicalEventId,
    DateTimeOffset ConfirmedAt);
