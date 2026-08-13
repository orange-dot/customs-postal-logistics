namespace CenterRuntime.Host;

public sealed record PostalSortExecutionRequest(
    Guid PostalSortCaseId,
    Guid RouteIntentId,
    Guid ReadObservationId,
    string TransitId,
    Guid HandlingCaseId,
    string PostalScheme,
    string PostalValue,
    string RecognitionOutcome,
    string? ObservedPostalScheme,
    string? ObservedPostalValue,
    string? RoutingCode,
    ulong PostalDeviceEpoch,
    ulong SourceSequence,
    DateTimeOffset SourceTime);
