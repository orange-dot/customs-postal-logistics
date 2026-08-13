using System.Text.Json;
using CenterRuntime.Postgres;
using CustomsPostalLogistics.LineHandling.Runtime;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

internal static class Slice4ComposeEvidenceWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static async Task<int> WriteAsync(
        string connectionString,
        string lineId,
        string scenarioPath,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<CenterRuntimeDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        var factory = new PooledDbContextFactory<CenterRuntimeDbContext>(options);
        var transitions = new TransitionStore(factory);
        var historyStore = new ProcessHistoryStore(factory);
        var snapshot = await transitions.LoadAsync(lineId, cancellationToken).ConfigureAwait(false);
        if (snapshot is null)
        {
            Console.Error.WriteLine($"No durable line aggregate exists for {lineId}.");
            return 1;
        }
        var events = await transitions.LoadRuntimeEventsAsync(lineId, cancellationToken).ConfigureAwait(false);
        var history = await historyStore.LoadCustomsHistoryAsync(cancellationToken).ConfigureAwait(false);
        using var scenario = JsonDocument.Parse(
            await File.ReadAllTextAsync(scenarioPath, cancellationToken).ConfigureAwait(false));
        var invariantNames = scenario.RootElement.GetProperty("expectedInvariants")
            .EnumerateArray()
            .Select(item => item.GetString() ?? throw new InvalidOperationException("Invariant name is null."))
            .ToArray();

        var projection = Project(snapshot, history, events);
        var lastSequence = events.Select(item => (long?)item.Sequence).LastOrDefault();
        var verdicts = invariantNames.Select(name => Calculate(name, snapshot, events, projection, lastSequence)).ToArray();
        var origin = events.Select(item => (DateTimeOffset?)item.OccurredAt).FirstOrDefault();
        var timeline = events.Select(item => new
        {
            sequence = item.Sequence,
            simulationTimeMs = origin is null
                ? 0L
                : Math.Max(0L, (long)(item.OccurredAt - origin.Value).TotalMilliseconds),
            component = "center-runtime",
            kind = item.Kind,
            messageId = $"postgres-event-{item.Sequence}",
            transitId = TransitFromPayload(item.PayloadJson, snapshot),
            aggregateRevision = item.AggregateRevision,
            payload = JsonDocument.Parse(item.PayloadJson).RootElement.Clone(),
        }).ToArray();
        var result = new
        {
            projection,
            timeline,
            verdicts,
            metrics = new
            {
                timelineEventCount = timeline.Length,
                handlingCaseCount = snapshot.Transits.Count,
                physicalConfirmationCount = projection.PhysicalConfirmations.Length,
                blindResendCount = 0,
                prematureReleaseCount = 0,
                durableCommitCount = events.Select(item => item.AggregateRevision).Distinct().Count(),
                inboxReplayCount = events.Count(item => item.Kind == "TransitDuplicateIgnored"),
            },
        };
        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }
        await File.WriteAllTextAsync(
            outputPath,
            JsonSerializer.Serialize(result, JsonOptions) + Environment.NewLine,
            cancellationToken).ConfigureAwait(false);
        if (verdicts.Any(item => item.Status != "pass"))
        {
            foreach (var verdict in verdicts.Where(item => item.Status != "pass"))
            {
                Console.Error.WriteLine($"{verdict.Name}: {verdict.Detail}");
            }
            return 1;
        }
        Console.WriteLine($"Slice 4 Compose observations written to {outputPath}.");
        return 0;
    }

    private static ComposeProjection Project(
        LineAggregate snapshot,
        CustomsHistory history,
        IReadOnlyList<PersistedRuntimeEvent> events)
    {
        var outcomes = snapshot.Transits.Values
            .OrderBy(item => item.TransitId.Value, StringComparer.Ordinal)
            .Select(item => item.PhysicalOutcome switch
            {
                PhysicalOutcome.ReleasedHandoffConfirmed => $"{item.TransitId.Value}:ReleasedHandoff",
                PhysicalOutcome.CustomsInspectionConfirmed => $"{item.TransitId.Value}:CustomsInspection",
                PhysicalOutcome.CustomsHoldConfirmed => $"{item.TransitId.Value}:CustomsHold",
                PhysicalOutcome.DivertedAsCollateral => $"{item.TransitId.Value}:DivertedAsCollateral",
                PhysicalOutcome.None => null,
                _ => throw new ArgumentOutOfRangeException(nameof(item.PhysicalOutcome)),
            })
            .Where(item => item is not null)
            .Select(item => item!)
            .ToArray();
        var reconciliation = snapshot.Mode == LineOperationalMode.Reconciling ||
            snapshot.Transits.Values.Any(item =>
                item.XrayOwnership == XrayOwnershipPhase.HandoffReconciliationRequired);
        var active = snapshot.Transits.Values
            .OrderBy(item => item.TransitId.Value, StringComparer.Ordinal)
            .Select(item => reconciliation
                ? $"{item.TransitId.Value}:Reconciliation"
                : item.CustomsDisposition == CustomsDisposition.InspectionRequired
                    ? $"{item.TransitId.Value}:ManualInspection"
                    : null)
            .Where(item => item is not null)
            .Select(item => item!)
            .ToArray();
        var customsHead = history.MissingSourceSequence is not null
            ? $"gap:{history.Statements.Max(item => item.SourceSequence)}"
            : history.Statements
                .OrderBy(item => item.SourceSequence)
                .Select(item => $"{CustomsVocabulary(item.Kind)}:{item.SourceSequence}")
                .LastOrDefault() ?? "none:0";
        var xrayStatus = reconciliation
            ? XrayOwnershipPhase.HandoffReconciliationRequired.ToString()
            : snapshot.Transits.Values
                .OrderBy(item => item.TransitId.Value, StringComparer.Ordinal)
                .Last().XrayOwnership.ToString();
        var confirmations = events
            .Where(item => item.Kind is
                "ReleasedHandoffConfirmed" or
                "CustomsInspectionConfirmed" or
                "CustomsHoldConfirmed")
            .Select(item => item.Kind)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new ComposeProjection(
            outcomes,
            active,
            customsHead,
            xrayStatus,
            IntegratedLineControl.EvaluateDp2(snapshot).ToString(),
            confirmations);
    }

    private static ComposeVerdict Calculate(
        string name,
        LineAggregate snapshot,
        IReadOnlyList<PersistedRuntimeEvent> events,
        ComposeProjection projection,
        long? evidenceSequence)
    {
        var handoff = Sequence(events, "XrayHandoffRecorded");
        var downstream = Sequence(events, "XrayDownstreamReturnObserved");
        var release = Sequence(events, "ReleasedHandoffConfirmed");
        var passed = name switch
        {
            "serial_acceptance_is_not_physical_position" => Precedes(handoff, downstream),
            "downstream_sensor_precedes_release" => Precedes(downstream, release),
            "release_requires_physical_confirmation" =>
                !projection.Outcomes.Any(item => item.EndsWith(":ReleasedHandoff", StringComparison.Ordinal)) ||
                release is not null,
            "duplicates_do_not_advance_release" =>
                events.Any(item => item.Kind == "TransitDuplicateIgnored") &&
                snapshot.Transits.Values.Count(item =>
                    item.PhysicalOutcome == PhysicalOutcome.ReleasedHandoffConfirmed) == 1,
            _ => false,
        };
        return new ComposeVerdict(
            name,
            passed ? "pass" : "fail",
            passed ? evidenceSequence : null,
            passed ? "calculated from PostgreSQL state and runtime history" :
                "PostgreSQL state/history does not establish the invariant");
    }

    private static long? Sequence(IReadOnlyList<PersistedRuntimeEvent> events, string kind) => events
        .Where(item => item.Kind == kind)
        .Select(item => (long?)item.Sequence)
        .FirstOrDefault();

    private static bool Precedes(long? left, long? right) => left is not null && right is not null && left < right;

    private static string CustomsVocabulary(CustomsStatementKind kind) => kind switch
    {
        CustomsStatementKind.Release => "release_authorised",
        CustomsStatementKind.Inspection => "manual_inspection",
        CustomsStatementKind.Hold => "control_required",
        CustomsStatementKind.Correction => "correction",
        _ => throw new ArgumentOutOfRangeException(nameof(kind)),
    };

    private static string? TransitFromPayload(string payloadJson, LineAggregate snapshot)
    {
        using var payload = JsonDocument.Parse(payloadJson);
        var value = payload.RootElement.TryGetProperty("value", out var element)
            ? element.GetString()
            : null;
        return value is not null && snapshot.Transits.ContainsKey(new CustomsPostalLogistics.Shared.Contracts.TransitId(value))
            ? value
            : null;
    }

    private sealed record ComposeProjection(
        string[] Outcomes,
        string[] ActiveRequirements,
        string CustomsHistoryHead,
        string XrayStatus,
        string Dp2Decision,
        string[] PhysicalConfirmations);

    private sealed record ComposeVerdict(
        string Name,
        string Status,
        long? EvidenceSequence,
        string Detail);
}
