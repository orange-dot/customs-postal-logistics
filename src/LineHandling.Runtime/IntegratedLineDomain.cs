using System.Collections.Immutable;
using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public enum LineOperationalMode
{
    Starting,
    Operational,
    Reconciling,
    Stopped,
}

public enum XrayOwnershipPhase
{
    MainLineOwned,
    HandoffToXrayPending,
    XrayOperationActive,
    HandbackPending,
    MainLineReturned,
    HandoffReconciliationRequired,
}

public enum TransitRoute
{
    ImportContinuation,
    Outward,
    Rework,
    ManualHandling,
    Unidentified,
}

public enum CustomsDisposition
{
    Unknown,
    ReleaseReady,
    InspectionRequired,
    HoldRequired,
}

public enum Dp2SurfaceDecision
{
    Release,
    Inspection,
    Hold,
}

public enum PhysicalOutcome
{
    None,
    ReleasedHandoffConfirmed,
    CustomsInspectionConfirmed,
    CustomsHoldConfirmed,
    DivertedAsCollateral,
}

public enum PhysicalEffectStatus
{
    Pending,
    Claimed,
    Written,
    DispatchUncertain,
    DeviceAcknowledged,
    PhysicallyObserved,
    Confirmed,
    ReconciliationRequired,
}

public sealed record EquipmentHealth(bool ModbusReady, bool XrayReady, bool MatrixReady);

public sealed record CoherentLineSnapshot(
    ulong SnapshotEpoch,
    ulong SnapshotSequence,
    long SourceRevision,
    DateTimeOffset ObservedAt,
    ImmutableArray<ulong> Dp1CandidateHashes,
    bool CandidateOverflow,
    bool XrayUpstreamBoundary,
    bool XrayDownstreamBoundary,
    int Dp2OccupancyCount,
    bool Dp2OccupancyConsistent,
    bool ReleaseConfirmation,
    bool InspectionConfirmation,
    bool HoldConfirmation);

public sealed record TransitState(
    TransitId TransitId,
    HandlingCaseId? HandlingCaseId,
    PostalItemIdentifier? PostalItemIdentifier,
    TransitRoute Route,
    string Location,
    XrayOwnershipPhase XrayOwnership,
    bool UpstreamDepartureConfirmed,
    bool XrayHandoffRecorded,
    bool XrayReturnReady,
    CustomsDisposition CustomsDisposition,
    int CustomsEpisode,
    PhysicalOutcome PhysicalOutcome);

public sealed record CommandLedgerEntry(
    Guid EffectId,
    long OwnerEpoch,
    long CommandSequence,
    string PayloadHash,
    string CommandKind,
    PhysicalEffectStatus Status,
    TransitId? TransitId,
    long ExpectedSnapshotRevision);

public sealed record LineAggregate(
    string LineId,
    LineOperationalMode Mode,
    ImmutableDictionary<TransitId, TransitState> Transits,
    ImmutableDictionary<string, ImmutableHashSet<TransitId>> SurfaceOccupancy,
    EquipmentHealth EquipmentHealth,
    CoherentLineSnapshot? LastCoherentSnapshot,
    ImmutableDictionary<Guid, CommandLedgerEntry> CommandLedger,
    long AggregateRevision,
    long LineOwnerEpoch)
{
    public static LineAggregate Starting(string lineId, long ownerEpoch) => new(
        lineId,
        LineOperationalMode.Starting,
        ImmutableDictionary<TransitId, TransitState>.Empty,
        ImmutableDictionary<string, ImmutableHashSet<TransitId>>.Empty,
        new EquipmentHealth(false, false, false),
        null,
        ImmutableDictionary<Guid, CommandLedgerEntry>.Empty,
        AggregateRevision: 0,
        LineOwnerEpoch: ownerEpoch);
}

public sealed record PhysicalEffect(
    Guid EffectId,
    long OwnerEpoch,
    long CommandSequence,
    string PayloadHash,
    string CommandKind,
    TransitId? TransitId,
    long ExpectedSnapshotRevision,
    PhysicalEffectStatus Status);

public sealed record DomainEvent(string Kind, string Payload, DateTimeOffset OccurredAt);

public sealed record IntegratedLineTransition(
    LineAggregate Snapshot,
    ImmutableArray<DomainEvent> Events,
    ImmutableArray<PhysicalEffect> PendingEffects);

public static class IntegratedLineControl
{
    public static IntegratedLineTransition ObserveCoherentSnapshot(
        LineAggregate aggregate,
        CoherentLineSnapshot snapshot)
    {
        if (snapshot.CandidateOverflow || snapshot.SnapshotSequence % 2 != 0)
        {
            return Reconcile(aggregate, snapshot.CandidateOverflow ? "candidate-overflow" : "torn-snapshot", snapshot.ObservedAt);
        }

        var next = aggregate with
        {
            Mode = LineOperationalMode.Operational,
            LastCoherentSnapshot = snapshot,
        };
        return NoEffects(next, new DomainEvent("CoherentLineSnapshotRecorded", snapshot.SourceRevision.ToString(), snapshot.ObservedAt));
    }

    public static IntegratedLineTransition TrackTransit(LineAggregate aggregate, TransitState transit, DateTimeOffset at)
    {
        if (aggregate.Transits.ContainsKey(transit.TransitId))
        {
            return NoEffects(aggregate, new DomainEvent("TransitDuplicateIgnored", transit.TransitId.Value, at));
        }

        return NoEffects(
            aggregate with { Transits = aggregate.Transits.Add(transit.TransitId, transit) },
            new DomainEvent("TransitTracked", transit.TransitId.Value, at));
    }

    public static IntegratedLineTransition ConfirmUpstreamDeparture(
        LineAggregate aggregate,
        TransitId transitId,
        DateTimeOffset at) => UpdateTransit(aggregate, transitId, transit =>
    {
        var phase = transit.XrayHandoffRecorded
            ? XrayOwnershipPhase.XrayOperationActive
            : XrayOwnershipPhase.HandoffToXrayPending;
        return transit with { UpstreamDepartureConfirmed = true, XrayOwnership = phase };
    }, "XrayUpstreamDepartureObserved", at);

    public static IntegratedLineTransition RecordXrayHandoff(
        LineAggregate aggregate,
        TransitId transitId,
        DateTimeOffset at) => UpdateTransit(aggregate, transitId, transit =>
    {
        var phase = transit.UpstreamDepartureConfirmed
            ? XrayOwnershipPhase.XrayOperationActive
            : XrayOwnershipPhase.HandoffToXrayPending;
        return transit with { XrayHandoffRecorded = true, XrayOwnership = phase };
    }, "XrayHandoffRecorded", at);

    public static IntegratedLineTransition RecordXrayReturnReady(
        LineAggregate aggregate,
        TransitId transitId,
        DateTimeOffset at) => UpdateTransit(aggregate, transitId, transit =>
        transit.XrayOwnership is XrayOwnershipPhase.XrayOperationActive or XrayOwnershipPhase.HandbackPending
            ? transit with { XrayReturnReady = true, XrayOwnership = XrayOwnershipPhase.HandbackPending }
            : transit with { XrayOwnership = XrayOwnershipPhase.HandoffReconciliationRequired },
        "XrayReturnReady",
        at);

    public static IntegratedLineTransition ConfirmDownstreamReturn(
        LineAggregate aggregate,
        TransitId expectedTransit,
        DateTimeOffset at) => UpdateTransit(aggregate, expectedTransit, transit =>
        transit.XrayReturnReady && transit.UpstreamDepartureConfirmed && transit.XrayHandoffRecorded
            ? transit with { XrayOwnership = XrayOwnershipPhase.MainLineReturned, Location = "main-line-returned" }
            : transit with { XrayOwnership = XrayOwnershipPhase.HandoffReconciliationRequired },
        "XrayDownstreamReturnObserved",
        at);

    public static IntegratedLineTransition SetDp2Occupancy(
        LineAggregate aggregate,
        ImmutableHashSet<TransitId> trackedOccupants,
        int observedCount,
        bool observationConsistent,
        DateTimeOffset at)
    {
        var known = trackedOccupants.All(aggregate.Transits.ContainsKey);
        var consistent = observationConsistent && observedCount == trackedOccupants.Count && known;
        var next = aggregate with
        {
            Mode = consistent ? aggregate.Mode : LineOperationalMode.Reconciling,
            SurfaceOccupancy = aggregate.SurfaceOccupancy.SetItem("dp2", trackedOccupants),
        };
        var code = consistent ? "Dp2OccupancyRecorded" : "Dp2OccupancyMismatch";
        return NoEffects(next, new DomainEvent(code, observedCount.ToString(), at));
    }

    public static Dp2SurfaceDecision EvaluateDp2(LineAggregate aggregate)
    {
        if (aggregate.Mode != LineOperationalMode.Operational ||
            !aggregate.SurfaceOccupancy.TryGetValue("dp2", out var occupants) ||
            occupants.Count == 0 ||
            occupants.Any(id => !aggregate.Transits.ContainsKey(id)))
        {
            return Dp2SurfaceDecision.Hold;
        }

        var dispositions = occupants.Select(id => aggregate.Transits[id].CustomsDisposition);
        return dispositions.Any(disposition => disposition is CustomsDisposition.HoldRequired or CustomsDisposition.Unknown)
            ? Dp2SurfaceDecision.Hold
            : dispositions.Any(disposition => disposition == CustomsDisposition.InspectionRequired)
                ? Dp2SurfaceDecision.Inspection
                : Dp2SurfaceDecision.Release;
    }

    public static IntegratedLineTransition ConfirmDp2PhysicalOutcome(
        LineAggregate aggregate,
        Dp2SurfaceDecision decision,
        DateTimeOffset at)
    {
        if (!aggregate.SurfaceOccupancy.TryGetValue("dp2", out var occupants) || occupants.Count == 0)
        {
            return Reconcile(aggregate, "dp2-confirmation-without-occupants", at);
        }

        var expected = EvaluateDp2(aggregate);
        if (expected != decision)
        {
            return Reconcile(aggregate, "dp2-confirmation-command-mismatch", at);
        }

        var transits = aggregate.Transits;
        foreach (var transitId in occupants)
        {
            var transit = transits[transitId];
            var outcome = decision switch
            {
                Dp2SurfaceDecision.Release => PhysicalOutcome.ReleasedHandoffConfirmed,
                Dp2SurfaceDecision.Inspection when transit.CustomsDisposition == CustomsDisposition.ReleaseReady =>
                    PhysicalOutcome.DivertedAsCollateral,
                Dp2SurfaceDecision.Inspection => PhysicalOutcome.CustomsInspectionConfirmed,
                Dp2SurfaceDecision.Hold => PhysicalOutcome.CustomsHoldConfirmed,
                _ => throw new ArgumentOutOfRangeException(nameof(decision)),
            };
            transits = transits.SetItem(transitId, transit with { PhysicalOutcome = outcome });
        }

        var kind = decision switch
        {
            Dp2SurfaceDecision.Release => "ReleasedHandoffConfirmed",
            Dp2SurfaceDecision.Inspection => "CustomsInspectionConfirmed",
            Dp2SurfaceDecision.Hold => "CustomsHoldConfirmed",
            _ => throw new ArgumentOutOfRangeException(nameof(decision)),
        };
        return NoEffects(aggregate with { Transits = transits }, new DomainEvent(kind, "dp2", at));
    }

    public static IntegratedLineTransition EnqueueEffect(
        LineAggregate aggregate,
        PhysicalEffect effect,
        DateTimeOffset at)
    {
        if (effect.OwnerEpoch != aggregate.LineOwnerEpoch || effect.Status != PhysicalEffectStatus.Pending)
        {
            return Reconcile(aggregate, "effect-owner-or-state-invalid", at);
        }

        var ledger = new CommandLedgerEntry(
            effect.EffectId,
            effect.OwnerEpoch,
            effect.CommandSequence,
            effect.PayloadHash,
            effect.CommandKind,
            effect.Status,
            effect.TransitId,
            effect.ExpectedSnapshotRevision);
        return new IntegratedLineTransition(
            aggregate with { CommandLedger = aggregate.CommandLedger.SetItem(effect.EffectId, ledger) },
            [new DomainEvent("PhysicalEffectPending", effect.EffectId.ToString("D"), at)],
            [effect]);
    }

    public static IntegratedLineTransition RecordEffectStatus(
        LineAggregate aggregate,
        Guid effectId,
        PhysicalEffectStatus status,
        DateTimeOffset at)
    {
        if (!aggregate.CommandLedger.TryGetValue(effectId, out var entry))
        {
            return Reconcile(aggregate, $"unknown-effect:{effectId:D}", at);
        }
        var next = aggregate with
        {
            CommandLedger = aggregate.CommandLedger.SetItem(effectId, entry with { Status = status }),
        };
        return NoEffects(next, new DomainEvent("PhysicalEffectStatusRecorded", $"{effectId:D}:{status}", at));
    }

    public static IntegratedLineTransition RequireReconciliation(
        LineAggregate aggregate,
        string reason,
        DateTimeOffset at) => Reconcile(aggregate, reason, at);

    private static IntegratedLineTransition UpdateTransit(
        LineAggregate aggregate,
        TransitId transitId,
        Func<TransitState, TransitState> update,
        string eventKind,
        DateTimeOffset at)
    {
        if (!aggregate.Transits.TryGetValue(transitId, out var transit))
        {
            return Reconcile(aggregate, $"unknown-transit:{transitId.Value}", at);
        }

        var updated = update(transit);
        var next = aggregate with
        {
            Transits = aggregate.Transits.SetItem(transitId, updated),
            Mode = updated.XrayOwnership == XrayOwnershipPhase.HandoffReconciliationRequired
                ? LineOperationalMode.Reconciling
                : aggregate.Mode,
        };
        return NoEffects(next, new DomainEvent(eventKind, transitId.Value, at));
    }

    private static IntegratedLineTransition Reconcile(
        LineAggregate aggregate,
        string reason,
        DateTimeOffset at) => NoEffects(
        aggregate with { Mode = LineOperationalMode.Reconciling },
        new DomainEvent("LineReconciliationRequired", reason, at));

    private static IntegratedLineTransition NoEffects(LineAggregate aggregate, DomainEvent domainEvent) =>
        new(aggregate, [domainEvent], []);
}
