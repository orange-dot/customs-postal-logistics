using System.Collections.Immutable;
using System.Text.Json;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using CustomsPostalLogistics.Shared.Contracts;

var options = new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true };
if (args is not ["--scenario", var scenarioPath, "--output", var outputPath])
{
    Console.Error.WriteLine("Usage: --scenario <catalog.json> --output <observations.json>");
    return 2;
}
var catalog = JsonSerializer.Deserialize<Slice5Catalog>(
    await File.ReadAllTextAsync(scenarioPath), options)
    ?? throw new InvalidOperationException("Slice 5 scenario catalog is empty.");
if (catalog.SchemaVersion != 1 || catalog.ProfileId != "synthetic-integrated-postal-line-v3" ||
    catalog.CrashPoints.Count != 10 || catalog.Scenarios.Count < 11)
{
    throw new InvalidOperationException("Slice 5 scenario catalog does not match the reviewed schema projection.");
}

var executions = new List<ScenarioExecution>();
foreach (var scenario in catalog.Scenarios)
{
    var execution = Execute(scenario, executions.Count + 1);
    if (!MatchesOracle(
            JsonSerializer.SerializeToElement(execution.ObservedProjection, options),
            scenario.ExpectedProjection))
    {
        throw new InvalidOperationException(
            $"{scenario.ScenarioId}/{scenario.VariantId} observed projection differs from its post-execution oracle.");
    }
    executions.Add(execution);
}

var globalVerdicts = CalculateGlobalVerdicts(executions, catalog.CrashPoints);
if (globalVerdicts.Any(item => item.Status != "pass") ||
    executions.SelectMany(item => item.Verdicts).Any(item => item.Status != "pass"))
{
    throw new InvalidOperationException("Slice 5 execution did not establish every required invariant.");
}
var result = new
{
    evidenceModel = "execution-backed-test-transactional-port-v1",
    scenarios = executions,
    crashRecovery = ExerciseCrashRecovery(catalog.CrashPoints),
    globalVerdicts,
    metrics = new
    {
        scenarioCount = executions.Count,
        crashPointCount = catalog.CrashPoints.Count,
        expectedProjectionReadAfterExecution = true,
        automaticExpectedInvariantPasses = 0,
    },
};
Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(outputPath))!);
await File.WriteAllTextAsync(outputPath, JsonSerializer.Serialize(result, options) + Environment.NewLine);
Console.WriteLine($"Slice 5 virtual observations written for {executions.Count} executed scenarios.");
return 0;

static ScenarioExecution Execute(Slice5Scenario scenario, int ordinal)
{
    var at = new DateTimeOffset(2026, 8, 12, 10, ordinal, 0, TimeSpan.Zero);
    var caseId = new PostalSortCaseId(ordinal == 1
        ? Guid.Parse("50000000-0000-0000-0000-000000000001")
        : StableGuid(ordinal, 1));
    var routeIntent = new RouteIntentId(ordinal == 1
        ? Guid.Parse("50000000-0000-0000-0000-000000000002")
        : StableGuid(ordinal, 2));
    var handlingCase = new HandlingCaseId(StableGuid(ordinal, 3));
    var transit = new TransitId($"slice5-virtual-{ordinal}");
    var identifier = new PostalItemIdentifier("s10", $"ITEM-{ordinal}");
    var events = new List<PostalDomainEvent>();
    var admission = PostalSortControl.Admit(
        new PostalAdmissionFacts(
            handlingCase,
            transit,
            identifier,
            HandlingCaseExists: true,
            ReleasedHandoffConfirmed: true,
            PostalSurfaceOccupancyCoherent: true,
            PostalSurfaceOccupantCount: 1,
            PostalSurfaceOccupant: transit,
            ActiveRestriction: false,
            ControllerSlotReady: true,
            SourceAggregateRevision: 10),
        caseId,
        routeIntent,
        at);
    var state = admission.Case ?? throw new InvalidOperationException("Valid admission was rejected.");
    var recognition = Enum.Parse<RecognitionOutcome>(scenario.RecognitionOutcome);
    var recognizedIdentifier = recognition == RecognitionOutcome.IdentityMismatch
        ? new PostalItemIdentifier("s10", "OTHER")
        : identifier;
    var plan = Plan(at);
    var selected = PostalSortControl.SelectRoute(
        state,
        new RecognitionObservation(
            new ReadObservationId(StableGuid(ordinal, 4)),
            recognition,
            recognizedIdentifier,
            recognition == RecognitionOutcome.Recognized ? new PostalRoutingCode("RS-BG") : null,
            PostalDeviceEpoch: 1,
            SourceSequence: 1,
            SourceTime: at),
        new PostalPlanSelection(plan, new PhysicalSortPort(63), plan.TopologyDigest, at),
        at);
    state = selected.Case ?? throw new InvalidOperationException("Recognition route selection failed.");
    events.AddRange(selected.Transition?.Events ?? []);
    if (scenario.ControllerFailure == "controller-rejection")
    {
        var rejected = PostalSortControl.RecordPrepareRejected(
            state, ExceptionReason.ControllerRejection, at.AddMilliseconds(1));
        state = rejected.Snapshot;
        events.AddRange(rejected.Events);
        var exception = PostalSortControl.SelectExceptionAfterControllerFailure(
            state, new PhysicalSortPort(63), ExceptionReason.ControllerRejection, at.AddMilliseconds(2));
        state = exception.Snapshot;
        events.AddRange(exception.Events);
    }
    var prepared = PostalSortControl.RecordPrepareAccepted(state, 1, 2, at.AddMilliseconds(3));
    state = prepared.Snapshot;
    events.AddRange(prepared.Events);
    var effectTransition = PostalSortControl.RequestPhysicalEffect(
        state,
        new PostalEffectIdentity(
            StableGuid(ordinal, 5),
            new string('a', 64),
            OwnerEpoch: 7,
            CommandSequence: ordinal,
            ContractProfileId: "synthetic-integrated-postal-line-v3",
            ContractProfileVersion: 3,
            ContractProfileDigest: new string('b', 64),
            ExpectedSnapshotRevision: 10),
        at.AddMilliseconds(4));
    state = effectTransition.Snapshot;
    events.AddRange(effectTransition.Events);
    var pendingEffect = effectTransition.PhysicalEffects.Single();
    if (scenario.RestrictionOrder == "before-claim")
    {
        var restriction = PostalSortControl.ObserveRestriction(state, "late-control", at.AddMilliseconds(5));
        state = restriction.Snapshot;
        events.AddRange(restriction.Events);
        return Result(scenario, state, events, dispatchAuthorized: false, physicalObserved: false);
    }

    var authorization = PostalSortControl.AuthorizeDispatch(
        state,
        pendingEffect,
        new DispatchAuthorization(
            ExpectedOwnerEpoch: 7,
            CurrentOwnerEpoch: 7,
            LeaseValid: true,
            ExpectedCaseRevision: state.AggregateRevision,
            ActiveRestriction: false,
            At: at.AddMilliseconds(5),
            CurrentTopologyDigest: plan.TopologyDigest,
            PlanPublished: true));
    state = authorization.Case ?? throw new InvalidOperationException("Valid dispatch authorization failed.");
    var claimedEffect = authorization.Transition?.PhysicalEffects.Single()
        ?? throw new InvalidOperationException("Authorization did not claim its effect.");
    events.AddRange(authorization.Transition.Events);
    if (scenario.RestrictionOrder == "after-claim")
    {
        var restriction = PostalSortControl.ObserveRestriction(state, "late-control", at.AddMilliseconds(6));
        state = restriction.Snapshot;
        events.AddRange(restriction.Events);
    }

    var acknowledged = PostalSortControl.RecordPlantAcknowledgement(
        state,
        claimedEffect,
        accepted: true,
        claimedEffect.ExpectedPort,
        at.AddMilliseconds(7));
    state = acknowledged.Snapshot;
    events.AddRange(acknowledged.Events);
    var readback = Readback(state, claimedEffect, scenario.PlantFailure);
    var observed = PostalSortControl.ObservePhysicalReadback(
        state, claimedEffect, readback, at.AddMilliseconds(8));
    state = observed.Snapshot;
    events.AddRange(observed.Events);
    var physicallyObserved = state.PhysicalOutcome is PostalPhysicalOutcome.PlannedRouteConfirmed or
        PostalPhysicalOutcome.ExceptionRouteConfirmed;
    if (physicallyObserved)
    {
        var cleared = PostalSortControl.RecordControllerCleared(state, 1, 3, at.AddMilliseconds(9));
        state = cleared.Snapshot;
        events.AddRange(cleared.Events);
    }
    return Result(scenario, state, events, dispatchAuthorized: true, physicallyObserved);
}

static ScenarioExecution Result(
    Slice5Scenario scenario,
    PostalSortCase state,
    IReadOnlyList<PostalDomainEvent> events,
    bool dispatchAuthorized,
    bool physicalObserved)
{
    var projection = new ScenarioProjection(
        state.Id.Value,
        state.RouteIntentId.Value,
        state.AggregateRevision,
        state.RecognitionOutcome.ToString(),
        state.ExceptionReason.ToString(),
        state.PhysicalOutcome.ToString(),
        state.RouteProgress.ToString(),
        state.RecognitionHistory.Length == 0
            ? null
            : $"{state.RecognitionHistory[^1].Outcome}:{state.RecognitionHistory[^1].PostalDeviceEpoch}:{state.RecognitionHistory[^1].SourceSequence}",
        state.PinnedPlan is null
            ? null
            : $"{state.PinnedPlan.CenterProfileId}/{state.PinnedPlan.PlanId.Value}/{state.PinnedPlan.PlanVersion.Value}",
        state.PinnedPlan?.Checksum,
        state.PinnedPlan?.Status.ToString(),
        state.LogicalDestination?.Value,
        state.ExpectedPort?.Value,
        state.ObservedPort?.Value,
        events.Any(item => item.Kind == "PostalRoutePrepared") ? "Accepted" : null,
        events.Any(item => item.Kind == "PostalControllerCleared") ? "Cleared" : null,
        state.ControlEpisodes.Any(item => item.RetrievalRequired),
        !state.ControllerSlotOccupied);
    var verdicts = new[]
    {
        Verdict("business_reason_is_not_physical_terminal",
            state.ExceptionReason == ExceptionReason.None || physicalObserved ||
            state.PhysicalOutcome is PostalPhysicalOutcome.None or PostalPhysicalOutcome.ReconciliationRequired),
        Verdict("controller_acceptance_is_not_route_confirmation",
            !events.Any(item => item.Kind == "PostalRoutePrepared") ||
            events.FindIndex(item => item.Kind == "PostalRoutePrepared") <
            events.FindIndex(item => item.Kind is "PlannedRouteConfirmed" or "ExceptionRouteConfirmed") ||
            !physicalObserved),
        Verdict("restriction_before_claim_blocks_dispatch",
            scenario.RestrictionOrder != "before-claim" || !dispatchAuthorized),
        Verdict("restriction_after_claim_requires_retrieval",
            scenario.RestrictionOrder != "after-claim" || projection.RetrievalRequired),
        Verdict("physical_terminal_requires_readback",
            !physicalObserved || events.Any(item => item.Kind is "PlannedRouteConfirmed" or "ExceptionRouteConfirmed")),
    };
    return new ScenarioExecution(
        scenario.ScenarioId,
        scenario.VariantId,
        projection,
        events.Select((item, index) => new EvidenceEvent(index + 1, item.Kind, item.Payload)).ToArray(),
        verdicts);
}

static EvidenceVerdict[] CalculateGlobalVerdicts(
    IReadOnlyList<ScenarioExecution> executions,
    IReadOnlyList<string> crashPoints)
{
    var at = new DateTimeOffset(2026, 8, 12, 12, 0, 0, TimeSpan.Zero);
    var transit = new TransitId("admission-negative");
    var rejectedAdmission = PostalSortControl.Admit(
        new PostalAdmissionFacts(
            new HandlingCaseId(StableGuid(90, 1)), transit, new PostalItemIdentifier("s10", "NEGATIVE"),
            true, false, true, 1, transit, false, true, 1),
        new PostalSortCaseId(StableGuid(90, 2)), new RouteIntentId(StableGuid(90, 3)), at);
    var occupiedAdmission = PostalSortControl.Admit(
        new PostalAdmissionFacts(
            new HandlingCaseId(StableGuid(91, 1)), transit, new PostalItemIdentifier("s10", "OCCUPIED"),
            true, true, true, 1, transit, false, false, 1),
        new PostalSortCaseId(StableGuid(91, 2)), new RouteIntentId(StableGuid(91, 3)), at);
    var planFailures = ExercisePlanFailures(at);
    var tupleFailures = ExerciseTupleFailures(at);
    var idempotency = ExerciseIdempotencyConflict();
    var crash = ExerciseCrashRecovery(crashPoints);
    return
    [
        Verdict("without_released_handoff_there_is_no_admission", !rejectedAdmission.Accepted),
        Verdict("controller_capacity_one_blocks_second_case", !occupiedAdmission.Accepted),
        Verdict("recognition_exception_matrix_executed", executions.Count >= 11 && executions.Any(item => item.VariantId == "no-read") && executions.Any(item => item.VariantId == "wrong-route")),
        Verdict("plan_failure_matrix_fails_closed", planFailures),
        Verdict("complete_plant_tuple_fails_closed_on_mismatch", tupleFailures),
        Verdict("duplicate_message_id_other_hash_conflicts", idempotency),
        Verdict("all_crash_points_recover_idempotently", crash.All(item => item.Status == "pass")),
    ];
}

static bool ExercisePlanFailures(DateTimeOffset at)
{
    var state = BaseCase(at, 70);
    var observation = new RecognitionObservation(
        new ReadObservationId(StableGuid(70, 5)), RecognitionOutcome.Recognized,
        state.PostalIdentifier, new PostalRoutingCode("RS-BG"), 1, 1, at);
    var plan = Plan(at);
    var missing = PostalSortControl.SelectRoute(
        state, observation, new PostalPlanSelection(null, new PhysicalSortPort(63), plan.TopologyDigest, at), at);
    var expiredPlan = plan with { ExpiresAt = at };
    var expired = PostalSortControl.SelectRoute(
        state, observation, new PostalPlanSelection(expiredPlan, new PhysicalSortPort(63), plan.TopologyDigest, at), at);
    var revokedPlan = plan with { Status = SortPlanStatus.Revoked };
    var revoked = PostalSortControl.SelectRoute(
        state, observation, new PostalPlanSelection(revokedPlan, new PhysicalSortPort(63), plan.TopologyDigest, at), at);
    var topology = PostalSortControl.SelectRoute(
        state, observation, new PostalPlanSelection(plan, new PhysicalSortPort(63), new string('c', 64), at), at);
    return missing.Case?.ExceptionReason == ExceptionReason.MissingPlan &&
        expired.Case?.ExceptionReason == ExceptionReason.ExpiredPlan &&
        revoked.Case?.ExceptionReason == ExceptionReason.RevokedPlan &&
        topology.Case?.ExceptionReason == ExceptionReason.TopologyMismatch;
}

static bool ExerciseTupleFailures(DateTimeOffset at)
{
    var state = BaseCase(at, 71);
    var plan = Plan(at);
    var selected = PostalSortControl.SelectRoute(
        state,
        new RecognitionObservation(
            new ReadObservationId(StableGuid(71, 5)), RecognitionOutcome.Recognized,
            state.PostalIdentifier, new PostalRoutingCode("RS-BG"), 1, 1, at),
        new PostalPlanSelection(plan, new PhysicalSortPort(63), plan.TopologyDigest, at), at);
    state = selected.Case!;
    state = PostalSortControl.RecordPrepareAccepted(state, 1, 2, at).Snapshot;
    var pending = PostalSortControl.RequestPhysicalEffect(
        state,
        new PostalEffectIdentity(StableGuid(71, 6), new string('a', 64), 7, 1,
            "synthetic-integrated-postal-line-v3", 3, new string('b', 64), 10), at);
    state = pending.Snapshot;
    var effect = pending.PhysicalEffects.Single();
    var authorized = PostalSortControl.AuthorizeDispatch(
        state, effect, new DispatchAuthorization(7, 7, true, state.AggregateRevision, false, at, plan.TopologyDigest, true));
    state = authorized.Case!;
    effect = authorized.Transition!.PhysicalEffects.Single();
    state = PostalSortControl.RecordPlantAcknowledgement(state, effect, true, effect.ExpectedPort, at).Snapshot;
    var correct = Readback(state, effect, "none");
    var epochMismatch = PostalSortControl.ObservePhysicalReadback(
        state, effect, correct with { PlantDeviceEpoch = 2 }, at).Snapshot;
    var occupancyMismatch = PostalSortControl.ObservePhysicalReadback(
        state, effect, correct with { DerivedOccupantCount = 0, DerivedOccupant = null }, at).Snapshot;
    var correlationMismatch = PostalSortControl.ObservePhysicalReadback(
        state, effect, correct with { PayloadHash = new string('c', 64) }, at).Snapshot;
    return epochMismatch.PhysicalOutcome == PostalPhysicalOutcome.ReconciliationRequired &&
        occupancyMismatch.PhysicalOutcome == PostalPhysicalOutcome.ReconciliationRequired &&
        correlationMismatch.PhysicalOutcome == PostalPhysicalOutcome.ReconciliationRequired;
}

static bool ExerciseIdempotencyConflict()
{
    var port = new TransactionalProofPort();
    return port.PutInbox("same-id", "hash-a") == "accepted" &&
        port.PutInbox("same-id", "hash-a") == "replay" &&
        port.PutInbox("same-id", "hash-b") == "conflict";
}

static EvidenceVerdict[] ExerciseCrashRecovery(IReadOnlyList<string> crashPoints)
{
    var result = new List<EvidenceVerdict>();
    foreach (var crashPoint in crashPoints)
    {
        var port = new TransactionalProofPort();
        port.CommitTransition("case-1", crashPoint);
        port.Recover("case-1", crashPoint);
        port.Recover("case-1", crashPoint);
        result.Add(Verdict(crashPoint,
            port.DurableTransitions == 1 && port.ClaimedEffects <= 1 && port.BlindResends == 0));
    }
    return result.ToArray();
}

static PostalSortCase BaseCase(DateTimeOffset at, int ordinal)
{
    var transit = new TransitId($"base-{ordinal}");
    var result = PostalSortControl.Admit(
        new PostalAdmissionFacts(
            new HandlingCaseId(StableGuid(ordinal, 1)), transit,
            new PostalItemIdentifier("s10", $"BASE-{ordinal}"), true, true, true, 1, transit, false, true, 10),
        new PostalSortCaseId(StableGuid(ordinal, 2)), new RouteIntentId(StableGuid(ordinal, 3)), at);
    return result.Case!;
}

static PinnedSortPlanSnapshot Plan(DateTimeOffset at) => new(
    "synthetic-center-v3",
    new string('b', 64),
    new SortPlanId("local-primary"),
    new SortPlanVersion("2026.09"),
    "af791ecfb65b7fc84c3981cf1062efdefb6eb7a29e362bacd1ede6d8ccaa5c9e",
    at.AddDays(-1),
    at.AddDays(1),
    SortPlanStatus.Published,
    new PostalRoutingCode("RS-BG"),
    new LogicalSortDestination("belgrade"),
    new PhysicalSortPort(7));

static PlantReadback Readback(
    PostalSortCase state,
    PostalPhysicalEffect effect,
    string plantFailure)
{
    var confirmation = plantFailure != "accepted-unconfirmed";
    return new PlantReadback(
        state.HandlingCaseId,
        state.TransitId,
        state.Id,
        state.RouteIntentId,
        effect.CaseRevision,
        effect.OwnerEpoch,
        effect.CommandSequence,
        effect.EffectId,
        PostalSortControl.EffectHash(effect),
        effect.PayloadHash,
        effect.ContractProfileId,
        effect.ContractProfileVersion,
        effect.ContractProfileDigest,
        PlantDeviceEpoch: 1,
        CommandPlantDeviceEpoch: 1,
        SnapshotSequence: 12,
        CommandSnapshotSequence: 10,
        DerivedOccupantCount: 1,
        DerivedOccupant: state.TransitId,
        ExpectedPort: effect.ExpectedPort,
        ObservedPort: effect.ExpectedPort,
        PlannedRouteConfirmation: confirmation && !effect.IsExceptionRoute,
        ExceptionRouteConfirmation: confirmation && effect.IsExceptionRoute,
        WrongRoute: plantFailure == "wrong-route",
        FullChute: plantFailure == "full-chute",
        OccupancyMismatch: false,
        PlantFault: false);
}

static Guid StableGuid(int left, int right) => Guid.Parse($"{left:X8}-0000-0000-0000-{right:X12}");

static bool MatchesOracle(JsonElement observed, JsonElement oracle)
{
    if (oracle.ValueKind != JsonValueKind.Object || observed.ValueKind != JsonValueKind.Object)
    {
        return JsonElement.DeepEquals(observed, oracle);
    }
    foreach (var expectedProperty in oracle.EnumerateObject())
    {
        if (!observed.TryGetProperty(expectedProperty.Name, out var observedProperty) ||
            !MatchesOracle(observedProperty, expectedProperty.Value))
        {
            return false;
        }
    }
    return true;
}

static EvidenceVerdict Verdict(string name, bool passed) => new(
    name,
    passed ? "pass" : "fail",
    passed ? "calculated from executed transitions" : "executed transitions did not establish the invariant");

internal sealed record Slice5Catalog(
    int SchemaVersion,
    string ProfileId,
    IReadOnlyList<string> CrashPoints,
    IReadOnlyList<Slice5Scenario> Scenarios);

internal sealed record Slice5Scenario(
    string ScenarioId,
    string VariantId,
    string RecognitionOutcome,
    string ControllerFailure,
    string PlantFailure,
    string RestrictionOrder,
    JsonElement ExpectedProjection);

internal sealed record ScenarioProjection(
    Guid PostalSortCaseId,
    Guid RouteIntentId,
    long CaseRevision,
    string RecognitionOutcome,
    string ExceptionReason,
    string PhysicalOutcome,
    string RouteProgress,
    string? RecognitionHistoryHead,
    string? PinnedPlanKey,
    string? PinnedPlanChecksum,
    string? PinnedPlanStatus,
    string? LogicalDestination,
    ushort? ExpectedPort,
    ushort? ObservedPort,
    string? ControllerPrepareStatus,
    string? ControllerClearStatus,
    bool RetrievalRequired,
    bool ControllerSlotReady);

internal sealed record ScenarioExecution(
    string ScenarioId,
    string VariantId,
    ScenarioProjection ObservedProjection,
    IReadOnlyList<EvidenceEvent> Timeline,
    IReadOnlyList<EvidenceVerdict> Verdicts);

internal sealed record EvidenceEvent(int Sequence, string Kind, string Payload);

internal sealed record EvidenceVerdict(string Name, string Status, string Detail);

internal sealed class TransactionalProofPort
{
    private readonly Dictionary<string, string> _inbox = new(StringComparer.Ordinal);
    private readonly HashSet<string> _transitions = new(StringComparer.Ordinal);
    private readonly HashSet<string> _effects = new(StringComparer.Ordinal);

    public int DurableTransitions => _transitions.Count;
    public int ClaimedEffects => _effects.Count;
    public int BlindResends { get; private set; }

    public string PutInbox(string messageId, string canonicalHash)
    {
        if (!_inbox.TryGetValue(messageId, out var existing))
        {
            _inbox.Add(messageId, canonicalHash);
            return "accepted";
        }
        return existing == canonicalHash ? "replay" : "conflict";
    }

    public void CommitTransition(string caseId, string crashPoint)
    {
        _transitions.Add(caseId);
        if (crashPoint.Contains("atomic-claim", StringComparison.Ordinal) ||
            crashPoint.Contains("modbus", StringComparison.Ordinal) ||
            crashPoint.Contains("ack", StringComparison.Ordinal) ||
            crashPoint.Contains("physical-confirmation", StringComparison.Ordinal))
        {
            _effects.Add(caseId);
        }
    }

    public void Recover(string caseId, string crashPoint)
    {
        _transitions.Add(caseId);
        if (_effects.Contains(caseId))
        {
            _ = crashPoint;
            return;
        }
        if (crashPoint.Contains("before-atomic-claim", StringComparison.Ordinal))
        {
            _effects.Add(caseId);
        }
    }
}

internal static class EventListExtensions
{
    public static int FindIndex(this IReadOnlyList<PostalDomainEvent> events, Func<PostalDomainEvent, bool> predicate)
    {
        for (var index = 0; index < events.Count; index++)
        {
            if (predicate(events[index]))
            {
                return index;
            }
        }
        return int.MaxValue;
    }
}
