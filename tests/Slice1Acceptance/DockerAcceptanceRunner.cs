using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;

namespace Slice1Acceptance;

internal static class DockerAcceptanceRunner
{
    public static async Task RunAsync(
        SliceScenario scenario,
        AcceptanceArguments arguments,
        CancellationToken cancellationToken)
    {
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(2) };
        var timeline = new ComponentTimelineWriter(
            arguments.RunId,
            "scenario-coordinator",
            "slice1-coordinator-v1",
            Path.Combine(arguments.ArtifactsPath, "components", "coordinator", "timeline.ndjson"),
            () => DateTimeOffset.UtcNow);
        await WaitReadyAsync(client, $"{arguments.PlantControlUrl}/health/ready", cancellationToken).ConfigureAwait(false);
        await WaitReadyAsync(client, $"{arguments.CenterUrl}/health/ready", cancellationToken).ConfigureAwait(false);
        timeline.Record("scenario_started", "sim-013");

        var stopwatch = Stopwatch.StartNew();
        foreach (var action in scenario.Actions)
        {
            await WaitUntilAsync(stopwatch, action.AtMs, cancellationToken).ConfigureAwait(false);
            timeline.Record(
                "scenario_action",
                $"scenario-{action.AtMs:D4}-{action.Kind}",
                payload: new Dictionary<string, object?> { ["kind"] = action.Kind, ["atMs"] = action.AtMs });
            if (action.Kind == "submit_movement")
            {
                await SubmitMovementAsync(client, arguments.CenterUrl!, action, timeline, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await ApplyPlantActionAsync(client, arguments.PlantControlUrl!, action, cancellationToken).ConfigureAwait(false);
            }
        }

        await WaitUntilAsync(stopwatch, scenario.MaxSimulationTimeMs, cancellationToken).ConfigureAwait(false);
        timeline.Record(
            "scenario_completed",
            "sim-013",
            "transit-final",
            new Dictionary<string, object?> { ["result"] = "completed" });
    }

    private static async Task SubmitMovementAsync(
        HttpClient client,
        string centerUrl,
        SliceAction action,
        ComponentTimelineWriter timeline,
        CancellationToken cancellationToken)
    {
        var movement = action.Movement ?? throw new InvalidDataException("submit_movement requires movement");
        using var response = await client.PostAsJsonAsync(
            $"{centerUrl}/simulation/v1/movements",
            movement,
            cancellationToken).ConfigureAwait(false);
        var status = response.StatusCode switch
        {
            HttpStatusCode.Accepted => "queued",
            HttpStatusCode.Conflict => "busy",
            HttpStatusCode.ServiceUnavailable => "unavailable",
            _ => $"http-{(int)response.StatusCode}",
        };
        timeline.Record(
            "movement_submitted",
            movement.CorrelationId,
            movement.TransitId,
            new Dictionary<string, object?> { ["status"] = status, ["intentId"] = movement.IntentId });
        if (movement.IntentId == "intent-final" && response.StatusCode != HttpStatusCode.Accepted)
        {
            throw new InvalidOperationException($"Final movement was not queued: {status}.");
        }
    }

    private static async Task ApplyPlantActionAsync(
        HttpClient client,
        string plantControlUrl,
        SliceAction action,
        CancellationToken cancellationToken)
    {
        object request = action.Kind switch
        {
            "inject_item" => new { kind = action.Kind, item = action.Item },
            "inject_fault" => new { kind = action.Kind, fault = action.Fault },
            "set_connection_state" => new { kind = action.Kind, boolValue = action.BoolValue },
            "restart_plant" => new { kind = action.Kind },
            _ => throw new InvalidDataException($"Unknown plant action {action.Kind}."),
        };
        using var message = new HttpRequestMessage(HttpMethod.Post, $"{plantControlUrl}/v1/actions")
        {
            Content = JsonContent.Create(request),
        };
        message.Headers.Add("X-Correlation-ID", $"scenario-{action.AtMs:D4}-{action.Kind}");
        using var response = await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
    }

    private static async Task WaitReadyAsync(
        HttpClient client,
        string url,
        CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 200; attempt++)
        {
            try
            {
                using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    return;
                }
            }
            catch (HttpRequestException)
            {
            }

            await Task.Delay(50, cancellationToken).ConfigureAwait(false);
        }

        throw new TimeoutException($"Readiness did not become true: {url}");
    }

    private static async Task WaitUntilAsync(
        Stopwatch stopwatch,
        int atMs,
        CancellationToken cancellationToken)
    {
        var remaining = TimeSpan.FromMilliseconds(atMs) - stopwatch.Elapsed;
        if (remaining > TimeSpan.Zero)
        {
            await Task.Delay(remaining, cancellationToken).ConfigureAwait(false);
        }
    }
}
