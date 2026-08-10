namespace CustomsPostalLogistics.LineHandling.Contracts;

public sealed record PhysicalConfirmation(
    string ConfirmationId,
    string TransitId,
    string ObservedDestination,
    string PhysicalEventId,
    DateTimeOffset ConfirmedAt);
