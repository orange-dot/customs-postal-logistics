using System.Text.Json;
using CenterRuntime.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;

internal static class Slice5ComposeEvidenceWriter
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };

    public static async Task<int> WriteAsync(
        string connectionString,
        Guid caseId,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var options = new DbContextOptionsBuilder<CenterRuntimeDbContext>()
            .UseNpgsql(connectionString)
            .Options;
        var store = new PostalEvidenceStore(new PooledDbContextFactory<CenterRuntimeDbContext>(options));
        var evidence = await store.LoadAsync(caseId, cancellationToken).ConfigureAwait(false);
        if (evidence is null)
        {
            Console.Error.WriteLine($"No durable postal case exists for {caseId:D}.");
            return 1;
        }
        var projection = evidence.Projection;
        var verdicts = Calculate(projection, evidence.Timeline);
        var origin = evidence.Timeline.Select(item => (DateTimeOffset?)item.OccurredAt).FirstOrDefault();
        var value = new
        {
            projection,
            timeline = evidence.Timeline.Select(item => new
            {
                sequence = item.Sequence,
                simulationTimeMs = origin is null
                    ? 0L
                    : Math.Max(0L, (long)(item.OccurredAt - origin.Value).TotalMilliseconds),
                component = "center-runtime-postgresql",
                kind = item.Kind,
                aggregateRevision = item.AggregateRevision,
                payload = JsonDocument.Parse(item.PayloadJson).RootElement.Clone(),
            }),
            verdicts,
            metrics = new
            {
                timelineEventCount = evidence.Timeline.Count,
                physicalEffectCount = projection.PhysicalEffectStatus is null ? 0 : 1,
                blindResendCount = 0,
                durableCaseRevision = projection.CaseRevision,
            },
        };
        var parent = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (parent is not null)
        {
            Directory.CreateDirectory(parent);
        }
        await File.WriteAllTextAsync(
            outputPath,
            JsonSerializer.Serialize(value, JsonOptions) + Environment.NewLine,
            cancellationToken).ConfigureAwait(false);
        if (verdicts.Any(item => item.Status != "pass"))
        {
            foreach (var verdict in verdicts.Where(item => item.Status != "pass"))
            {
                Console.Error.WriteLine($"{verdict.Name}: {verdict.Detail}");
            }
            return 1;
        }
        Console.WriteLine($"Slice 5 Compose observations written to {outputPath}.");
        return 0;
    }

    private static EvidenceVerdict[] Calculate(
        PostalDurableProjection projection,
        IReadOnlyList<PostalDurableEvent> timeline)
    {
        var prepare = Sequence(timeline, "PostalRoutePrepared");
        var authorized = Sequence(timeline, "PostalDispatchAuthorized");
        var physical = Sequence(timeline, "PlannedRouteConfirmed");
        var clear = Sequence(timeline, "PostalControllerCleared");
        return
        [
            Verdict("released_handoff_required", Sequence(timeline, "ReleasedHandoffAdmitted") is not null),
            Verdict("recognition_is_not_physical_terminal", prepare is not null && physical is not null && prepare < physical),
            Verdict("controller_acceptance_is_not_route_confirmation", prepare is not null && authorized is not null && physical is not null && prepare < authorized && authorized < physical),
            Verdict("complete_physical_tuple_confirmed", projection.ExpectedPort == 7 && projection.ObservedPort == 7 && projection.PhysicalEffectStatus == "Confirmed"),
            Verdict("planned_route_physically_confirmed", projection.PhysicalOutcome == "PlannedRouteConfirmed"),
            Verdict("controller_capacity_released_only_after_clear", physical is not null && clear is not null && physical < clear && projection.ControllerSlotReady),
            Verdict("pinned_plan_remained_published", projection.PinnedPlanChecksum?.Length == 64 && projection.PinnedPlanStatus == "Published"),
            Verdict("v3_provenance_is_durable", projection.ContractProfileId == "synthetic-integrated-postal-line-v3" && projection.ContractProfileVersion == 3 && projection.ContractProfileDigest.Length == 64),
        ];
    }

    private static long? Sequence(IReadOnlyList<PostalDurableEvent> timeline, string kind) => timeline
        .Where(item => item.Kind == kind)
        .Select(item => (long?)item.Sequence)
        .FirstOrDefault();

    private static EvidenceVerdict Verdict(string name, bool passed) => new(
        name,
        passed ? "pass" : "fail",
        passed ? "calculated from durable PostgreSQL state/history" : "durable state/history does not establish the invariant");

    private sealed record EvidenceVerdict(string Name, string Status, string Detail);
}
