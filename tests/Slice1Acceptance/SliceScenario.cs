using System.Text.Json;
using System.Text.Json.Serialization;

namespace Slice1Acceptance;

internal sealed record SliceScenario(
    string ScenarioId,
    string SchemaVersion,
    string Description,
    ulong Seed,
    string ProfileId,
    int StepMs,
    int MaxSimulationTimeMs,
    SliceAction[] Actions,
    string[] ExpectedInvariants)
{
    public static SliceScenario Load(string path)
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        };
        var scenario = JsonSerializer.Deserialize<SliceScenario>(File.ReadAllText(path), options)
            ?? throw new InvalidDataException("Scenario contains JSON null.");
        scenario.Validate();
        return scenario;
    }

    private void Validate()
    {
        if (ScenarioId != "SIM-013" || SchemaVersion != "1" ||
            ProfileId != "synthetic-conveyor-v1" || Seed != 1013 ||
            StepMs != 100 || MaxSimulationTimeMs != 8000)
        {
            throw new InvalidDataException("SIM-013 header is not the reviewed Slice 1 contract.");
        }

        if (Actions.Length is < 1 or > 64 ||
            Actions.Any(action => action.AtMs < 0 || action.AtMs > MaxSimulationTimeMs) ||
            !Actions.Select(action => action.AtMs).SequenceEqual(Actions.Select(action => action.AtMs).Order()))
        {
            throw new InvalidDataException("SIM-013 actions are unbounded or unordered.");
        }

        var knownKinds = new HashSet<string>(StringComparer.Ordinal)
        {
            "inject_item",
            "inject_fault",
            "set_connection_state",
            "restart_plant",
            "submit_movement",
        };
        if (Actions.Any(action => !knownKinds.Contains(action.Kind)))
        {
            throw new InvalidDataException("SIM-013 contains an unknown action kind.");
        }

        var expected = new[]
        {
            "acknowledgement_is_not_confirmation",
            "rejected_write_has_no_physical_effect",
            "stale_state_blocks_confirmation",
            "disconnect_blocks_confirmation",
            "restart_requires_reconciliation",
            "fresh_correlated_exit_confirms",
        };
        if (!ExpectedInvariants.SequenceEqual(expected, StringComparer.Ordinal))
        {
            throw new InvalidDataException("SIM-013 invariant vocabulary has drifted.");
        }
    }
}

internal sealed record SliceAction(
    int AtMs,
    string Kind,
    SliceItem? Item,
    SliceFault? Fault,
    bool? BoolValue,
    SliceMovement? Movement);

internal sealed record SliceItem(
    string Id,
    double LengthMm,
    double VelocityMmPerSecond,
    string ExpectedExit);

internal sealed record SliceFault(string Kind, string? Target, bool Active);

internal sealed record SliceMovement(
    string IntentId,
    string TransitId,
    string Destination,
    string CorrelationId);
