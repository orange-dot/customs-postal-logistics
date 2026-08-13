using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using CustomsPostalLogistics.PostalSorting.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;
using CustomsPostalLogistics.PostalSorting.Tcp;
using CustomsPostalLogistics.Shared.Contracts;
using PostalSortingChecks;

var tests = new (string Name, Func<Task> Run)[]
{
    ("admission prerequisites", () => RunSync(AdmissionPrerequisites)),
    ("recognition dimensions", () => RunSync(RecognitionDimensions)),
    ("restriction linearization", () => RunSync(RestrictionLinearization)),
    ("plant correlation", () => RunSync(PlantCorrelation)),
    ("sort plan canonicalization", () => RunSync(SortPlanCanonicalization)),
    ("postal TCP framing", PostalTcpFraming),
    ("postal source sequence", () => RunSync(PostalSourceSequence)),
};

foreach (var test in tests)
{
    await test.Run();
    Console.WriteLine($"PASS {test.Name}");
}

Console.WriteLine($"Postal Sorting checks passed: {tests.Length}.");
return 0;

static Task RunSync(Action action)
{
    action();
    return Task.CompletedTask;
}

static void AdmissionPrerequisites()
{
    var facts = ValidAdmissionFacts();
    var ids = TestIds();
    Check.That(PostalSortControl.Admit(
        facts with { ReleasedHandoffConfirmed = false }, ids.CaseId, ids.RouteId, ids.At).Code == "released-handoff-not-confirmed",
        "admission must require physical release confirmation");
    Check.That(PostalSortControl.Admit(
        facts with { PostalSurfaceOccupantCount = 2 }, ids.CaseId, ids.RouteId, ids.At).Code == "postal-surface-occupancy-incoherent",
        "admission must require exactly one coherent occupant");
    Check.That(PostalSortControl.Admit(
        facts with { ActiveRestriction = true }, ids.CaseId, ids.RouteId, ids.At).Code == "active-restriction",
        "admission must reject active restrictions");
    Check.That(PostalSortControl.Admit(
        facts with { ControllerSlotReady = false }, ids.CaseId, ids.RouteId, ids.At).Code == "controller-capacity-one",
        "admission must enforce controller capacity one");

    var admitted = PostalSortControl.Admit(facts, ids.CaseId, ids.RouteId, ids.At);
    Check.That(admitted is { Accepted: true, Case: not null }, "valid released handoff must be admitted");
    Check.That(admitted.Case!.PhysicalOutcome == PostalPhysicalOutcome.None, "admission is not a physical terminal");
}

static void RecognitionDimensions()
{
    var ids = TestIds();
    var state = AdmittedCase();
    var noRead = new RecognitionObservation(
        new ReadObservationId(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001")),
        RecognitionOutcome.NoRead,
        null,
        null,
        10,
        1,
        ids.At);
    var noReadResult = PostalSortControl.SelectRoute(state, noRead, PlanSelection(), ids.At);
    Check.That(noReadResult.Transition!.Snapshot.ExceptionReason == ExceptionReason.NoRead,
        "no-read reason must remain explicit");
    Check.That(noReadResult.Transition.Snapshot.PhysicalOutcome == PostalPhysicalOutcome.None,
        "no-read must not be a physical terminal");
    Check.That(noReadResult.Transition.Snapshot.IsExceptionRoute,
        "no-read must select exception routing");

    var recognized = new RecognitionObservation(
        new ReadObservationId(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002")),
        RecognitionOutcome.Recognized,
        state.PostalIdentifier,
        new PostalRoutingCode(" rs-bg "),
        10,
        1,
        ids.At);
    var selected = PostalSortControl.SelectRoute(state, recognized, PlanSelection(), ids.At);
    Check.That(selected.Transition!.Snapshot.PinnedPlan?.Checksum == new string('a', 64),
        "recognized route must pin key and checksum");
    Check.That(selected.Transition.Snapshot.LogicalDestination == new LogicalSortDestination("belgrade"),
        "recognized route must retain logical destination");
    Check.That(selected.Transition.Snapshot.PhysicalOutcome == PostalPhysicalOutcome.None,
        "route selection must not move physical state");

    var prepared = PostalSortControl.RecordPrepareAccepted(selected.Transition.Snapshot, 10, 2, ids.At);
    Check.That(prepared.Snapshot.RouteProgress == RouteProgress.Prepared,
        "controller acceptance must stop at Prepared");
    Check.That(prepared.Snapshot.PhysicalOutcome == PostalPhysicalOutcome.None,
        "controller acceptance is not route confirmation");
}

static void RestrictionLinearization()
{
    var ids = TestIds();
    var prepared = PreparedCase();
    var requested = PostalSortControl.RequestPhysicalEffect(prepared, EffectIdentity(), ids.At);
    var pending = requested.PhysicalEffects.Single();

    var before = PostalSortControl.ObserveRestriction(requested.Snapshot, "late-hold", ids.At);
    Check.That(before.Snapshot.RouteProgress == RouteProgress.ControllerClearPending,
        "restriction before claim must prevent positive dispatch and clear prepared controller");
    Check.That(before.Snapshot.ControlEpisodes.All(episode => !episode.RetrievalRequired),
        "restriction before claim must not invent retrieval history");
    var rejected = PostalSortControl.AuthorizeDispatch(before.Snapshot, pending, Authorization(before.Snapshot));
    Check.That(!rejected.Accepted && rejected.Code == "active-restriction",
        "restricted positive effect must not be claimed");

    var authorized = PostalSortControl.AuthorizeDispatch(requested.Snapshot, pending, Authorization(requested.Snapshot));
    Check.That(authorized.Accepted && authorized.Transition!.PhysicalEffects.Single().Status == PostalPhysicalEffectStatus.Claimed,
        "linearization transaction must authorize and claim one effect");
    var authorizedTransition = authorized.Transition ?? throw new InvalidOperationException("authorization transition missing");
    var after = PostalSortControl.ObserveRestriction(authorizedTransition.Snapshot, "late-hold", ids.At);
    Check.That(after.Snapshot.ControlEpisodes.Single(episode => episode.RetrievalRequired).Kind == "RetrievalRequired",
        "restriction after claim must append retrieval episode");
    Check.That(after.Snapshot.RouteProgress == RouteProgress.DispatchAuthorized,
        "later restriction must not rewrite linearization order");
}

static void PlantCorrelation()
{
    var ids = TestIds();
    var requested = PostalSortControl.RequestPhysicalEffect(PreparedCase(), EffectIdentity(), ids.At);
    var pending = requested.PhysicalEffects.Single();
    var authorized = PostalSortControl.AuthorizeDispatch(requested.Snapshot, pending, Authorization(requested.Snapshot));
    var claimed = authorized.Transition!.PhysicalEffects.Single();
    var awaiting = PostalSortControl.RecordPlantAcknowledgement(
        authorized.Transition.Snapshot, claimed, accepted: true, claimed.ExpectedPort, ids.At);
    var readback = MatchingReadback(awaiting.Snapshot, claimed);
    var confirmed = PostalSortControl.ObservePhysicalReadback(awaiting.Snapshot, claimed, readback, ids.At);
    Check.That(confirmed.Snapshot.PhysicalOutcome == PostalPhysicalOutcome.PlannedRouteConfirmed,
        "complete newer readback tuple must physically confirm planned route");
    Check.That(confirmed.Snapshot.RouteProgress == RouteProgress.ControllerClearPending,
        "physical outcome must retain capacity until clear confirmation");

    var epochChanged = PostalSortControl.ObservePhysicalReadback(
        awaiting.Snapshot,
        claimed,
        readback with { PlantDeviceEpoch = readback.PlantDeviceEpoch + 1 },
        ids.At);
    Check.That(epochChanged.Snapshot.PhysicalOutcome == PostalPhysicalOutcome.ReconciliationRequired,
        "device epoch change must reconcile");
    var wrongPort = PostalSortControl.ObservePhysicalReadback(
        awaiting.Snapshot,
        claimed,
        readback with { ObservedPort = new PhysicalSortPort(99) },
        ids.At);
    Check.That(wrongPort.Snapshot.PhysicalOutcome == PostalPhysicalOutcome.ReconciliationRequired,
        "port mismatch must reconcile");
    var wrongRoute = PostalSortControl.ObservePhysicalReadback(
        awaiting.Snapshot,
        claimed,
        readback with { WrongRoute = true },
        ids.At);
    Check.That(wrongRoute.Snapshot.PhysicalOutcome == PostalPhysicalOutcome.ReconciliationRequired,
        "wrong-route bit must reconcile");

    var cleared = PostalSortControl.RecordControllerCleared(confirmed.Snapshot, 10, 3, ids.At);
    Check.That(cleared.Snapshot is { RouteProgress: RouteProgress.ControllerCleared, ControllerSlotOccupied: false },
        "only confirmed clear may free capacity-one slot");
}

static void SortPlanCanonicalization()
{
    var first = """
        {
          "entries": [
            {"physicalPort": 7, "logicalDestination": " Belgrade ", "routingCode": " rs-bg "},
            {"routingCode": "RS-NS", "logicalDestination": "Novi Sad", "physicalPort": 8}
          ],
          "expiresAt": "2026-09-01T00:00:00.0000000+00:00",
          "effectiveFrom": "2026-08-01T00:00:00.0000000+00:00",
          "planVersion": " 2026.08 ",
          "planId": " local-primary ",
          "topologyDigest": "ABCDEF",
          "centerProfileId": " synthetic-center-v3 ",
          "schemaVersion": 1
        }
        """;
    var second = """
        {"schemaVersion":1,"centerProfileId":"synthetic-center-v3","topologyDigest":"abcdef","planId":"local-primary","planVersion":"2026.08","effectiveFrom":"2026-08-01T00:00:00.0000000Z","expiresAt":"2026-09-01T00:00:00.0000000Z","entries":[{"routingCode":"RS-NS","logicalDestination":"Novi Sad","physicalPort":8},{"routingCode":"RS-BG","logicalDestination":"Belgrade","physicalPort":7}]}
        """;
    var canonicalA = SortPlanCanonicalizer.ParseAndCanonicalize(Encoding.UTF8.GetBytes(first));
    var canonicalB = SortPlanCanonicalizer.ParseAndCanonicalize(Encoding.UTF8.GetBytes(second));
    Check.That(canonicalA.Checksum == canonicalB.Checksum && canonicalA.CanonicalJson == canonicalB.CanonicalJson,
        "schema-shaped canonicalization must ignore input property and entry order");
    var fixture = SortPlanCanonicalizer.ParseAndCanonicalize(
        File.ReadAllBytes("contracts/postal/fixtures/local-sort-plan-v1.json"));
    using var goldenDocument = JsonDocument.Parse(
        File.ReadAllBytes("contracts/postal/golden/sort-plan-v1.json"));
    var golden = goldenDocument.RootElement;
    Check.That(
        fixture.Checksum == golden.GetProperty("checksum").GetString() &&
        fixture.CanonicalJson == golden.GetProperty("canonicalJson").GetString(),
        "C# canonicalizer must match the cross-language golden vector");
    Check.That(canonicalA.Checksum.Length == 64 && canonicalA.Checksum.All(character => !char.IsAsciiLetterUpper(character)),
        "sort plan checksum must be lowercase SHA-256");

    Check.Throws<FormatException>(() => SortPlanCanonicalizer.ParseAndCanonicalize(Encoding.UTF8.GetBytes(
        second.Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"schemaVersion\":1", StringComparison.Ordinal))),
        "duplicate properties must fail closed");
    Check.Throws<FormatException>(() => SortPlanCanonicalizer.ParseAndCanonicalize(Encoding.UTF8.GetBytes(
        second.Replace("\"schemaVersion\":1", "\"schemaVersion\":1,\"unknown\":true", StringComparison.Ordinal))),
        "unknown properties must fail closed");
}

static async Task PostalTcpFraming()
{
    var body = JsonSerializer.SerializeToElement(new
    {
        postalSortCaseId = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001"),
        routeIntentId = Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001"),
        caseRevision = 4,
        physicalPort = 7,
        exceptionRoute = false,
    });
    var envelope = new PostalTcpEnvelope(
        "postal-tcp-v1",
        PostalMessageKind.PreparePostalRoute,
        "request-1",
        null,
        new PostalOperationId("operation-1"),
        4,
        10,
        1,
        DateTimeOffset.Parse("2026-08-12T00:00:00+00:00"),
        PostalTcpWire.HashBody(body),
        body);
    await using var output = new MemoryStream();
    await PostalTcpWire.WriteAsync(output, envelope, CancellationToken.None);
    var bytes = output.ToArray();
    await using var fragmented = new FragmentedReadStream(bytes, 1);
    var decoded = await PostalTcpWire.ReadAsync(fragmented, CancellationToken.None);
    var mapped = PostalTcpMapper.ToRouteCommand(decoded);
    Check.That(mapped.PhysicalPort == new PhysicalSortPort(7) && decoded.TargetOperationId == new PostalOperationId("operation-1"),
        "fragmented frame must decode without losing typed identity");

    await using var coalesced = new MemoryStream(bytes.Concat(bytes).ToArray());
    var first = await PostalTcpWire.ReadAsync(coalesced, CancellationToken.None);
    var second = await PostalTcpWire.ReadAsync(coalesced, CancellationToken.None);
    Check.That(first.RequestMessageId == second.RequestMessageId,
        "coalesced frames must preserve exact boundaries");

    await ExpectProtocolError([0, 0, 0, 0], "zero-length-frame");
    await ExpectProtocolError([0, 1, 0, 1], "oversize-frame");
    await ExpectProtocolError([0, 0, 0, 3, 0xff, 0xfe, 0xfd], "invalid-utf8");
}

static void PostalSourceSequence()
{
    var cursor = new PostalObservationCursor(5, 10);
    Check.That(cursor.Classify(5, 11) == PostalSequenceDisposition.Applied, "next source sequence must apply");
    Check.That(cursor.Classify(5, 10) == PostalSequenceDisposition.Duplicate, "same source sequence must be duplicate");
    Check.That(cursor.Classify(5, 9) == PostalSequenceDisposition.Reordered, "older source sequence must be rejected");
    Check.That(cursor.Classify(5, 12) == PostalSequenceDisposition.Gap, "source gap must request replay");
    Check.That(cursor.Classify(6, 1) == PostalSequenceDisposition.DeviceEpochChanged, "device restart must reconcile");
}

static async Task ExpectProtocolError(byte[] bytes, string expectedCode)
{
    await using var stream = new MemoryStream(bytes);
    try
    {
        await PostalTcpWire.ReadAsync(stream, CancellationToken.None);
    }
    catch (PostalProtocolException error)
    {
        Check.That(error.Code == expectedCode, $"expected {expectedCode}, observed {error.Code}");
        return;
    }
    throw new InvalidOperationException($"expected protocol failure {expectedCode}");
}

static PostalAdmissionFacts ValidAdmissionFacts()
{
    var ids = TestIds();
    return new PostalAdmissionFacts(
        ids.HandlingCaseId,
        ids.TransitId,
        ids.PostalIdentifier,
        HandlingCaseExists: true,
        ReleasedHandoffConfirmed: true,
        PostalSurfaceOccupancyCoherent: true,
        PostalSurfaceOccupantCount: 1,
        PostalSurfaceOccupant: ids.TransitId,
        ActiveRestriction: false,
        ControllerSlotReady: true,
        SourceAggregateRevision: 12);
}

static PostalSortCase AdmittedCase()
{
    var ids = TestIds();
    return PostalSortControl.Admit(ValidAdmissionFacts(), ids.CaseId, ids.RouteId, ids.At).Case!;
}

static PostalSortCase PreparedCase()
{
    var ids = TestIds();
    var state = AdmittedCase();
    var recognized = new RecognitionObservation(
        new ReadObservationId(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000002")),
        RecognitionOutcome.Recognized,
        state.PostalIdentifier,
        new PostalRoutingCode("RS-BG"),
        10,
        1,
        ids.At);
    var selected = PostalSortControl.SelectRoute(state, recognized, PlanSelection(), ids.At).Transition!.Snapshot;
    return PostalSortControl.RecordPrepareAccepted(selected, 10, 2, ids.At).Snapshot;
}

static PostalPlanSelection PlanSelection()
{
    var at = TestIds().At;
    return new PostalPlanSelection(
        new PinnedSortPlanSnapshot(
            "synthetic-center-v3",
            new string('b', 64),
            new SortPlanId("local-primary"),
            new SortPlanVersion("2026.08"),
            new string('a', 64),
            at.AddDays(-1),
            at.AddDays(1),
            SortPlanStatus.Published,
            new PostalRoutingCode("RS-BG"),
            new LogicalSortDestination("belgrade"),
            new PhysicalSortPort(7)),
        new PhysicalSortPort(63),
        new string('b', 64),
        at);
}

static PostalEffectIdentity EffectIdentity() => new(
    Guid.Parse("cccccccc-0000-0000-0000-000000000001"),
    new string('c', 64),
    4,
    20,
    "synthetic-integrated-postal-line-v3",
    3,
    new string('d', 64),
    42);

static DispatchAuthorization Authorization(PostalSortCase state) => new(
    ExpectedOwnerEpoch: 4,
    CurrentOwnerEpoch: 4,
    LeaseValid: true,
    ExpectedCaseRevision: state.AggregateRevision,
    ActiveRestriction: state.ActiveRestriction,
    At: TestIds().At,
    CurrentTopologyDigest: new string('b', 64),
    PlanPublished: true);

static PlantReadback MatchingReadback(PostalSortCase state, PostalPhysicalEffect effect) => new(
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
    PlantDeviceEpoch: 9,
    CommandPlantDeviceEpoch: 9,
    SnapshotSequence: 102,
    CommandSnapshotSequence: 100,
    DerivedOccupantCount: 1,
    DerivedOccupant: state.TransitId,
    effect.ExpectedPort,
    effect.ExpectedPort,
    PlannedRouteConfirmation: true,
    ExceptionRouteConfirmation: false,
    WrongRoute: false,
    FullChute: false,
    OccupancyMismatch: false,
    PlantFault: false);

static (PostalSortCaseId CaseId, RouteIntentId RouteId, HandlingCaseId HandlingCaseId, TransitId TransitId,
    PostalItemIdentifier PostalIdentifier, DateTimeOffset At) TestIds() => (
    new PostalSortCaseId(Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001")),
    new RouteIntentId(Guid.Parse("bbbbbbbb-0000-0000-0000-000000000001")),
    new HandlingCaseId(Guid.Parse("dddddddd-0000-0000-0000-000000000001")),
    new TransitId("transit-postal-1"),
    new PostalItemIdentifier("s10", "RR000000001RS"),
    DateTimeOffset.Parse("2026-08-12T00:00:00+00:00"));
