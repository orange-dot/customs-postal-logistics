using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;

namespace Slice1Acceptance;

internal static class VirtualAcceptanceRunner
{
    public static async Task RunAsync(
        SliceScenario scenario,
        AcceptanceArguments arguments,
        CancellationToken cancellationToken)
    {
        var components = Path.Combine(arguments.ArtifactsPath, "components");
        var clock = new ManualTimeProvider();
        var plantTimeline = new ComponentTimelineWriter(
            arguments.RunId,
            "conveyor-plant",
            "plant-v1-in-process",
            Path.Combine(components, "plant", "timeline.ndjson"),
            clock.GetUtcNow);
        var centerTimeline = new ComponentTimelineWriter(
            arguments.RunId,
            "center-runtime",
            "line-control-v1",
            Path.Combine(components, "center", "timeline.ndjson"),
            clock.GetUtcNow);
        var coordinatorTimeline = new ComponentTimelineWriter(
            arguments.RunId,
            "scenario-coordinator",
            "slice1-coordinator-v1",
            Path.Combine(components, "coordinator", "timeline.ndjson"),
            clock.GetUtcNow);
        var plant = new InProcessPlant(clock, plantTimeline);
        var controller = new LineController(
            plant,
            new InMemoryLineSnapshotStore(),
            new TimelineLineEventSink(centerTimeline),
            clock,
            LineControlOptions.SyntheticSlice1);

        coordinatorTimeline.Record("scenario_started", "sim-013");
        await controller.RunCycleAsync(cancellationToken).ConfigureAwait(false);
        for (var nowMs = 0; nowMs <= scenario.MaxSimulationTimeMs; nowMs += scenario.StepMs)
        {
            foreach (var action in scenario.Actions.Where(action => action.AtMs == nowMs))
            {
                coordinatorTimeline.Record(
                    "scenario_action",
                    $"scenario-{nowMs:D4}-{action.Kind}",
                    payload: new Dictionary<string, object?> { ["kind"] = action.Kind, ["atMs"] = nowMs });
                if (action.Kind == "submit_movement")
                {
                    Submit(controller, action, coordinatorTimeline, clock.GetUtcNow());
                }
                else
                {
                    plant.Apply(action);
                }
            }

            await controller.RunCycleAsync(cancellationToken).ConfigureAwait(false);
            if (nowMs == scenario.MaxSimulationTimeMs)
            {
                break;
            }

            plant.Advance(scenario.StepMs);
            clock.Advance(TimeSpan.FromMilliseconds(scenario.StepMs));
        }

        if (controller.LastConfirmation is not { TransitId.Value: "transit-final" })
        {
            throw new InvalidOperationException("Virtual SIM-013 did not produce the final physical confirmation.");
        }

        coordinatorTimeline.Record(
            "scenario_completed",
            "sim-013",
            "transit-final",
            new Dictionary<string, object?> { ["result"] = "completed" });
    }

    private static void Submit(
        ILineHandlingPort lineHandling,
        SliceAction action,
        ComponentTimelineWriter timeline,
        DateTimeOffset now)
    {
        var movement = action.Movement ?? throw new InvalidDataException("submit_movement requires movement");
        var destination = movement.Destination switch
        {
            "normal" => LineDestination.Normal,
            "exception" => LineDestination.Exception,
            _ => throw new InvalidDataException("Unknown movement destination."),
        };
        var intent = new MovementIntent(
            new MovementIntentId(movement.IntentId),
            new TransitId(movement.TransitId),
            destination,
            new CorrelationId(movement.CorrelationId),
            now);
        var status = lineHandling.Submit(intent) switch
        {
            MovementQueued => "queued",
            LineBusy => "busy",
            LineUnavailable => "unavailable",
            null => "invalid-default",
        };
        timeline.Record(
            "movement_submitted",
            movement.CorrelationId,
            movement.TransitId,
            new Dictionary<string, object?> { ["status"] = status, ["intentId"] = movement.IntentId });
        if (movement.IntentId == "intent-final" && status != "queued")
        {
            throw new InvalidOperationException($"Final movement was not queued: {status}.");
        }
    }
}
