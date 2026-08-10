namespace CenterRuntime.Host;

public sealed record MovementIntentRequest(
    string IntentId,
    string TransitId,
    string Destination,
    string CorrelationId);
