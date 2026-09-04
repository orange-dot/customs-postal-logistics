using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text;
using System.Text.Json;
using CenterRuntime.Host;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;
using CustomsPostalLogistics.Xray.Contracts;
using CustomsPostalLogistics.Xray.Runtime;
using CustomsPostalLogistics.Xray.Serial;

var checks = new (string Name, Func<Task> Run)[]
{
    ("shared identity canonicalization", () => Run(CheckSharedIdentities)),
    ("simulation control authentication and request validation", () => Run(CheckSimulationControlSecurity)),
    ("dual physical and controller handoff truth", () => Run(CheckHandoffTruth)),
    ("customs gap, scoped resolution, and later episode", () => Run(CheckCustomsHistory)),
    ("set-valued DP2 collateral decision", () => Run(CheckDp2Decision)),
    ("X-ray status recovery", () => Run(CheckXrayRecovery)),
    ("X-ray serial v2 wire and response loss", CheckSerialV2Async),
};

foreach (var check in checks)
{
    try
    {
        await check.Run();
        Console.WriteLine($"PASS {check.Name}");
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"FAIL {check.Name}: {error.Message}");
        return 1;
    }
}

Console.WriteLine("Slice 4 domain and adapter checks passed.");
return 0;

static Task Run(Action action)
{
    action();
    return Task.CompletedTask;
}

static void CheckSharedIdentities()
{
    var first = new PostalItemIdentifier("  SYNTHETIC_code ", " e\u0301-Case ");
    var second = new PostalItemIdentifier("synthetic_code", "é-Case");
    Equal(first, second, "postal canonical equality");
    Equal("synthetic_code:é-Case", first.Canonical, "postal canonical form");
    Throws<ArgumentException>(() => _ = new PostalItemIdentifier("9-invalid", "value"));
    Throws<ArgumentException>(() => _ = new TransitId(" "));
    Throws<ArgumentException>(() => _ = new HandlingCaseId(Guid.Empty));
    Throws<ArgumentException>(() => _ = new TransitId(new string('t', TransitId.MaximumLength + 1)));
    Throws<ArgumentException>(() => _ = new PostalItemIdentifier(
        new string('s', PostalItemIdentifier.MaximumSchemeLength + 1),
        "value"));
    Throws<ArgumentException>(() => _ = new PostalItemIdentifier(
        "synthetic",
        new string('v', PostalItemIdentifier.MaximumValueLength + 1)));
}

static void CheckSimulationControlSecurity()
{
    var token = new string('a', SimulationControlAccess.MinimumTokenLength);
    SimulationControlAccess.ValidateConfiguration("http://127.0.0.1:18081", token, false);
    SimulationControlAccess.ValidateConfiguration("http://0.0.0.0:18081", token, true);
    Throws<InvalidOperationException>(() =>
        SimulationControlAccess.ValidateConfiguration("http://0.0.0.0:18081", token, false));
    Throws<ArgumentException>(() =>
        SimulationControlAccess.ValidateConfiguration("http://127.0.0.1:18081", "short", false));
    True(SimulationControlAccess.IsAuthorized($"Bearer {token}", token), "matching bearer token authorizes");
    True(!SimulationControlAccess.IsAuthorized($"Bearer {token}x", token), "different bearer token rejects");
    True(!SimulationControlAccess.IsAuthorized(null, token), "missing bearer token rejects");

    var handlingCaseId = Guid.Parse("50000000-0000-0000-0000-000000000001");
    var valid = new ReleasedHandoffSeedRequest("transit", handlingCaseId, "s10", "ITEM-1");
    True(valid.TryCreateTransit(out var transit), "valid released handoff parses before mailbox admission");
    Equal("transit", transit.TransitId.Value, "validated transit identity");

    var empty = valid with { TransitId = " " };
    True(!empty.TryCreateTransit(out _), "empty transit rejects before mailbox admission");
    var oversized = valid with { TransitId = new string('t', TransitId.MaximumLength + 1) };
    True(!oversized.TryCreateTransit(out _), "oversized transit rejects before mailbox admission");
}

static void CheckHandoffTruth()
{
    var at = DateTimeOffset.Parse("2026-08-11T10:00:00Z");
    var transit = Transit("handoff", CustomsDisposition.ReleaseReady);
    var aggregate = LineAggregate.Starting("line", 7) with { Mode = LineOperationalMode.Operational };
    aggregate = IntegratedLineControl.TrackTransit(aggregate, transit, at).Snapshot;
    aggregate = IntegratedLineControl.RecordXrayHandoff(aggregate, transit.TransitId, at).Snapshot;
    Equal(XrayOwnershipPhase.HandoffToXrayPending, aggregate.Transits[transit.TransitId].XrayOwnership,
        "serial acceptance cannot establish physical departure");
    aggregate = IntegratedLineControl.ConfirmUpstreamDeparture(aggregate, transit.TransitId, at).Snapshot;
    Equal(XrayOwnershipPhase.XrayOperationActive, aggregate.Transits[transit.TransitId].XrayOwnership,
        "both facts activate X-ray ownership");
    aggregate = IntegratedLineControl.RecordXrayReturnReady(aggregate, transit.TransitId, at).Snapshot;
    Equal(XrayOwnershipPhase.HandbackPending, aggregate.Transits[transit.TransitId].XrayOwnership,
        "return-ready is not physical return");
    aggregate = IntegratedLineControl.ConfirmDownstreamReturn(aggregate, transit.TransitId, at).Snapshot;
    Equal(XrayOwnershipPhase.MainLineReturned, aggregate.Transits[transit.TransitId].XrayOwnership,
        "downstream plant observation returns ownership");

    var mismatch = LineAggregate.Starting("line-2", 8) with { Mode = LineOperationalMode.Operational };
    mismatch = IntegratedLineControl.TrackTransit(mismatch, Transit("mismatch", CustomsDisposition.Unknown), at).Snapshot;
    mismatch = IntegratedLineControl.ConfirmDownstreamReturn(mismatch, new TransitId("mismatch"), at).Snapshot;
    Equal(LineOperationalMode.Reconciling, mismatch.Mode, "premature downstream signal fails closed");
}

static void CheckCustomsHistory()
{
    var caseId = new HandlingCaseId(Guid.Parse("50000000-0000-0000-0000-000000000001"));
    var at = DateTimeOffset.Parse("2026-08-11T10:00:00Z");
    var history = CustomsHistory.Empty;
    history = CustomsControl.Append(history, Statement("s1", caseId, 1, CustomsStatementKind.Release, "release", "v1", 1, at));
    history = CustomsControl.Append(history, Statement("s3", caseId, 3, CustomsStatementKind.Hold, "control", "v1", 2, at));
    Equal(2L, history.MissingSourceSequence, "gap must be explicit");
    Equal(CustomsDisposition.HoldRequired, CustomsControl.Evaluate(history, caseId), "gap blocks release");
    history = CustomsControl.Append(history, Statement("s2", caseId, 2, CustomsStatementKind.Release, "release", "v2", 1, at));
    Equal(null, history.MissingSourceSequence, "filled gap advances stable cursor");
    history = CustomsControl.Resolve(history, new ManualResolution(
        "r1",
        caseId,
        ImmutableHashSet.Create(("control", "v1")),
        at));
    Equal(CustomsDisposition.Unknown, CustomsControl.Evaluate(history, caseId), "resolution is not release");
    history = CustomsControl.Append(history, Statement("s4", caseId, 4, CustomsStatementKind.Hold, "control", "v2", 3, at));
    Equal(CustomsDisposition.HoldRequired, CustomsControl.Evaluate(history, caseId), "later restriction opens a new episode");
}

static void CheckDp2Decision()
{
    var at = DateTimeOffset.Parse("2026-08-11T10:00:00Z");
    var release = Transit("release", CustomsDisposition.ReleaseReady) with { Location = "dp2" };
    var inspect = Transit("inspect", CustomsDisposition.InspectionRequired) with { Location = "dp2" };
    var aggregate = LineAggregate.Starting("line", 3) with
    {
        Mode = LineOperationalMode.Operational,
        Transits = ImmutableDictionary<TransitId, TransitState>.Empty
            .Add(release.TransitId, release)
            .Add(inspect.TransitId, inspect),
    };
    aggregate = IntegratedLineControl.SetDp2Occupancy(
        aggregate,
        ImmutableHashSet.Create(release.TransitId, inspect.TransitId),
        2,
        true,
        at).Snapshot;
    Equal(Dp2SurfaceDecision.Inspection, IntegratedLineControl.EvaluateDp2(aggregate), "restrictive surface decision");
    aggregate = IntegratedLineControl.ConfirmDp2PhysicalOutcome(aggregate, Dp2SurfaceDecision.Inspection, at).Snapshot;
    Equal(PhysicalOutcome.DivertedAsCollateral, aggregate.Transits[release.TransitId].PhysicalOutcome,
        "release-ready neighbour keeps legal disposition while diverted");
    Equal(CustomsDisposition.ReleaseReady, aggregate.Transits[release.TransitId].CustomsDisposition,
        "collateral diversion does not rewrite customs disposition");
    Equal(PhysicalOutcome.CustomsInspectionConfirmed, aggregate.Transits[inspect.TransitId].PhysicalOutcome,
        "inspection confirmation is separate physical truth");

    var unknown = aggregate with
    {
        SurfaceOccupancy = aggregate.SurfaceOccupancy.SetItem("dp2", ImmutableHashSet.Create(new TransitId("unknown"))),
    };
    Equal(Dp2SurfaceDecision.Hold, IntegratedLineControl.EvaluateDp2(unknown), "unknown occupant fails closed");
}

static void CheckXrayRecovery()
{
    var operation = new XrayOperationRecord(
        new XrayOperationId("operation-1"),
        new TransitId("transit-1"),
        "payload-hash",
        XrayOperationKind.Clear,
        11,
        5,
        XrayOperationStatus.Accepted);
    var accepted = XrayOperationControl.ApplyStatus(
        XrayProcessState.Empty,
        operation,
        Result(operation, 11, XrayOperationStatus.Completed));
    True(accepted is XrayStatusApplied, "completed status applies idempotently");
    var notSeen = XrayOperationControl.ApplyStatus(
        XrayProcessState.Empty,
        operation,
        Result(operation, 11, XrayOperationStatus.NotSeen));
    True(notSeen is XrayIdenticalRetryAllowed, "same-epoch not-seen permits identical retry");
    var restarted = XrayOperationControl.ApplyStatus(
        XrayProcessState.Empty,
        operation,
        Result(operation, 12, XrayOperationStatus.OperationUnknownAfterRestart));
    True(restarted is XrayReconciliationRequired, "changed device epoch reconciles");
    var conflict = XrayOperationControl.ApplyStatus(
        XrayProcessState.Empty,
        operation,
        Result(operation, 11, XrayOperationStatus.OperationConflict) with { PayloadHash = "different" });
    True(conflict is XrayReconciliationRequired, "same identity with another payload conflicts");
}

static async Task CheckSerialV2Async()
{
    var operationId = new XrayOperationId("operation-wire");
    var response = Frame(0x81, new
    {
        operationId = operationId.Value,
        payloadHash = "hash",
        deviceEpoch = 4,
        lineOwnerEpoch = 9,
        operationKind = "clear",
        status = "completed",
    });
    await using var stream = new ScriptedStream(response);
    await using var adapter = new XrayV2SerialAdapter(
        stream,
        new XrayV2SerialOptions(2048, TimeSpan.FromSeconds(1)),
        TimeProvider.System,
        leaveOpen: true);
    var outcome = await adapter.ExecuteAsync(
        new XrayV2OperationCommand(operationId, "hash", 9, XrayOperationKind.Clear),
        CancellationToken.None);
    True(outcome is XrayV2ResultReceived({ Status: XrayOperationStatus.Completed }), "v2 result mapping");
    Equal((byte)2, stream.Written[2], "runtime emits only frame version 2");

    await using var lostStream = new ScriptedStream([]);
    await using var lostAdapter = new XrayV2SerialAdapter(
        lostStream,
        new XrayV2SerialOptions(2048, TimeSpan.FromSeconds(1)),
        TimeProvider.System,
        leaveOpen: true);
    var lost = await lostAdapter.ExecuteAsync(
        new XrayV2OperationCommand(new XrayOperationId("lost"), "hash", 9, XrayOperationKind.Clear),
        CancellationToken.None);
    True(lost is XrayV2DispatchUncertain, "response loss is neither success nor failure");
}

static TransitState Transit(string id, CustomsDisposition disposition) => new(
    new TransitId(id),
    new HandlingCaseId(Guid.Parse("50000000-0000-0000-0000-000000000001")),
    new PostalItemIdentifier("synthetic", id),
    TransitRoute.ImportContinuation,
    "dp1",
    XrayOwnershipPhase.MainLineOwned,
    false,
    false,
    false,
    disposition,
    1,
    PhysicalOutcome.None);

static CustomsStatement Statement(
    string id,
    HandlingCaseId caseId,
    long sequence,
    CustomsStatementKind kind,
    string requirement,
    string evidence,
    int episode,
    DateTimeOffset at) => new(
        id, caseId, sequence, CustomsStatementSource.RemoteAuthority, kind,
        requirement, evidence, episode, null, at);

static XrayOperationResult Result(
    XrayOperationRecord operation,
    long deviceEpoch,
    XrayOperationStatus status) => new(
        operation.OperationId,
        operation.PayloadHash,
        deviceEpoch,
        operation.LineOwnerEpoch,
        operation.OperationKind,
        status,
        null);

static byte[] Frame(byte kind, object body)
{
    var payload = JsonSerializer.SerializeToUtf8Bytes(body, new JsonSerializerOptions(JsonSerializerDefaults.Web));
    var frame = new byte[7 + payload.Length + 4];
    frame[0] = (byte)'X';
    frame[1] = (byte)'R';
    frame[2] = 2;
    frame[4] = kind;
    BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(5), checked((ushort)payload.Length));
    payload.CopyTo(frame, 7);
    BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(frame.Length - 4), Crc32(frame.AsSpan(0, frame.Length - 4)));
    return frame;
}

static uint Crc32(ReadOnlySpan<byte> bytes)
{
    var crc = uint.MaxValue;
    foreach (var current in bytes)
    {
        crc ^= current;
        for (var bit = 0; bit < 8; bit++)
        {
            crc = (crc >> 1) ^ (0xedb88320u & unchecked((uint)-(int)(crc & 1)));
        }
    }
    return ~crc;
}

static void True(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static void Equal<T>(T expected, T actual, string message)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"{message}: expected={expected} actual={actual}");
    }
}

static void Throws<TException>(Action action) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException)
    {
        return;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

file sealed class ScriptedStream(byte[] response) : Stream
{
    private readonly MemoryStream _response = new(response, writable: false);
    private readonly MemoryStream _written = new();

    public byte[] Written => _written.ToArray();
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    public override int Read(byte[] buffer, int offset, int count) => _response.Read(buffer, offset, count);
    public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
        _response.ReadAsync(buffer, cancellationToken);
    public override void Write(byte[] buffer, int offset, int count) => _written.Write(buffer, offset, count);
    public override ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default) =>
        _written.WriteAsync(buffer, cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
