using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.Shared.Contracts;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace CenterRuntime.Host;

public static class SimulationMovementEndpoint
{
    public static IResult Submit(
        MovementIntentRequest request,
        ILineHandlingPort lineHandling,
        DateTimeOffset requestedAt)
    {
        if (string.IsNullOrWhiteSpace(request.IntentId) ||
            string.IsNullOrWhiteSpace(request.TransitId) ||
            string.IsNullOrWhiteSpace(request.CorrelationId) ||
            !TryDestination(request.Destination, out var destination))
        {
            return Results.BadRequest(new { code = "invalid-movement-intent" });
        }

        var intent = new MovementIntent(
            new MovementIntentId(request.IntentId),
            new TransitId(request.TransitId),
            destination,
            new CorrelationId(request.CorrelationId),
            requestedAt);
        return lineHandling.Submit(intent) switch
        {
            MovementQueued(var intentId) => Results.Accepted(value: new
            {
                status = "queued",
                intentId = intentId.Value,
            }),
            LineBusy(var code) => Results.Conflict(new { code }),
            LineUnavailable(var code) => Results.Json(new { code }, statusCode: 503),
            null => Results.Json(new { code = "invalid-default-submit-outcome" }, statusCode: 503),
        };
    }

    private static bool TryDestination(string value, out LineDestination destination)
    {
        switch (value)
        {
            case "normal":
                destination = LineDestination.Normal;
                return true;
            case "exception":
                destination = LineDestination.Exception;
                return true;
            default:
                destination = default;
                return false;
        }
    }
}
