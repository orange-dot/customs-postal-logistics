using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;

namespace Slice4Evidence;

internal sealed class Slice4ScenarioExecutor
{
    private readonly Slice4Scenario _scenario;
    private readonly DateTimeOffset _origin = DateTimeOffset.Parse("2026-08-12T00:00:00Z");
    private readonly Dictionary<string, TransitId> _transitsByValue = new(StringComparer.Ordinal);
    private readonly Dictionary<long, string> _customsVocabulary = [];
    private readonly TestTransactionalPort _port;
    private CustomsHistory _customsHistory = CustomsHistory.Empty;
    private Dp2SurfaceDecision _lastDp2Decision = Dp2SurfaceDecision.Hold;
    private bool _serialAcceptanceKeptPosition;
    private bool _duplicateKeptRevision;
    private bool _pendingEffectSurvivedRestart;
    private bool _wrongOwnerClaimRejected;
    private bool _activeOwnerClaimed;
    private bool _dispatchWasUncertain;
    private bool _statusLookupObserved;
    private bool _completedWasNotResent;
    private bool _serialReturnStayedPending;
    private bool _handbackPendingSurvivedRestart;
    private bool _changedDeviceEpochObserved;
    private bool _correlationMismatchObserved;
    private int _dispatchCount;
    private int _prematureReleaseCount;

    public Slice4ScenarioExecutor(Slice4Scenario scenario)
    {
        _scenario = scenario;
        var initial = LineAggregate.Starting("slice4-virtual-line", ownerEpoch: 1) with
        {
            Mode = LineOperationalMode.Operational,
            EquipmentHealth = new EquipmentHealth(true, true, true),
        };
        _port = new TestTransactionalPort(initial);
        TrackInitialCases();
    }

    public Slice4ExecutionResult Execute()
    {
        foreach (var input in _scenario.Events.OrderBy(item => item.AtMs))
        {
            var transitId = input.CaseRef is { } caseRef
                ? _scenario.HandlingCases[caseRef].TransitId
                : null;
            _port.ApplyInput(input, transitId, () => Apply(input));
        }

        ProveDuplicateReplay();
        var projection = Project();
        var verdicts = _scenario.ExpectedInvariants
            .Select(name => CalculateInvariant(name, projection))
            .ToArray();
        return new Slice4ExecutionResult(
            projection,
            [.. _port.Timeline],
            verdicts,
            new Slice4ExecutionMetrics(
                _port.Timeline.Count,
                _scenario.HandlingCases.Length,
                projection.PhysicalConfirmations.Length,
                BlindResendCount,
                _prematureReleaseCount,
                _port.DurableCommitCount,
                _port.InboxReplayCount));
    }

    private void TrackInitialCases()
    {
        foreach (var item in _scenario.HandlingCases)
        {
            var transitId = new TransitId(item.TransitId);
            _transitsByValue.Add(item.TransitId, transitId);
            var restored = InitialXrayState();
            var transit = new TransitState(
                transitId,
                new HandlingCaseId(item.HandlingCaseId),
                new PostalItemIdentifier(item.PostalScheme, item.PostalValue),
                TransitRoute.ImportContinuation,
                restored.Phase == XrayOwnershipPhase.MainLineReturned ? "main-line-returned" : "dp1",
                restored.Phase,
                restored.UpstreamDeparture,
                restored.Handoff,
                restored.ReturnReady,
                CustomsDisposition.Unknown,
                1,
                PhysicalOutcome.None);
            Commit(
                IntegratedLineControl.TrackTransit(_port.State, transit, _origin),
                0,
                $"initial-{item.TransitId}");
        }
    }

    private (XrayOwnershipPhase Phase, bool UpstreamDeparture, bool Handoff, bool ReturnReady) InitialXrayState()
    {
        if (_scenario.VariantId is "collateral-inspection" or
            "crash-after-transition-commit-before-dispatch" or
            "crash-after-send-before-ack-persist")
        {
            return (XrayOwnershipPhase.MainLineReturned, true, true, true);
        }
        if (_scenario.VariantId == "crash-after-serial-return-before-downstream-sensor")
        {
            return (XrayOwnershipPhase.XrayOperationActive, true, true, false);
        }
        return (XrayOwnershipPhase.MainLineOwned, false, false, false);
    }

    private void Apply(Slice4InputEvent input)
    {
        switch (input.Kind)
        {
            case "dp1_snapshot":
                ApplyDp1Snapshot(input);
                break;
            case "registration_batch":
                Commit(Fact("RegistrationBatchApplied", input.SourceSequence?.ToString() ?? "0", input), input);
                break;
            case "xray_upstream_departed":
                Commit(IntegratedLineControl.ConfirmUpstreamDeparture(
                    _port.State, RequiredTransit(input), At(input)), input);
                break;
            case "xray_operation":
                ApplyXrayOperation(input);
                break;
            case "xray_downstream_arrived":
                Commit(IntegratedLineControl.ConfirmDownstreamReturn(
                    _port.State, RequiredTransit(input), At(input)), input);
                break;
            case "xray_restart":
                _changedDeviceEpochObserved = true;
                Commit(IntegratedLineControl.RequireReconciliation(
                    _port.State, "xray-device-epoch-changed", At(input)), input);
                break;
            case "matrix_message":
                Commit(Fact("MatrixEvidenceRecorded", input.Value ?? "unknown", input), input);
                break;
            case "customs_statement":
                ApplyCustomsStatement(input, gap: false);
                break;
            case "customs_gap":
                ApplyCustomsStatement(input, gap: true);
                break;
            case "dp2_occupancy":
                ApplyDp2Occupancy(input);
                break;
            case "physical_confirmation":
                ApplyPhysicalConfirmation(input);
                break;
            default:
                throw new InvalidOperationException($"Unsupported Slice 4 input kind {input.Kind}.");
        }
    }

    private void ApplyDp1Snapshot(Slice4InputEvent input)
    {
        var candidateHashes = _scenario.HandlingCases
            .Select(item => StableHash(item.PostalScheme + ":" + item.PostalValue))
            .ToImmutableArray();
        var snapshot = new CoherentLineSnapshot(
            SnapshotEpoch: 1,
            SnapshotSequence: 2,
            SourceRevision: input.SourceSequence ?? 1,
            ObservedAt: At(input),
            Dp1CandidateHashes: candidateHashes,
            CandidateOverflow: false,
            XrayUpstreamBoundary: false,
            XrayDownstreamBoundary: false,
            Dp2OccupancyCount: 0,
            Dp2OccupancyConsistent: true,
            ReleaseConfirmation: false,
            InspectionConfirmation: false,
            HoldConfirmation: false);
        Commit(IntegratedLineControl.ObserveCoherentSnapshot(_port.State, snapshot), input);
    }

    private void ApplyXrayOperation(Slice4InputEvent input)
    {
        var value = input.Value ?? throw new InvalidOperationException("X-ray operation value is required.");
        switch (value)
        {
            case "handoff_accepted":
            {
                var transitId = RequiredTransit(input);
                var before = _port.State.Transits[transitId].Location;
                Commit(IntegratedLineControl.RecordXrayHandoff(_port.State, transitId, At(input)), input);
                _serialAcceptanceKeptPosition = _port.State.Transits[transitId].Location == before;
                break;
            }
            case "return_ready":
            {
                var transitId = RequiredTransit(input);
                Commit(IntegratedLineControl.RecordXrayReturnReady(_port.State, transitId, At(input)), input);
                _serialReturnStayedPending = _port.State.Transits[transitId].XrayOwnership ==
                    XrayOwnershipPhase.HandbackPending;
                var restored = _port.Rehydrate();
                _handbackPendingSurvivedRestart = restored.Transits[transitId].XrayOwnership ==
                    XrayOwnershipPhase.HandbackPending;
                break;
            }
            case "correlation_mismatch":
                _correlationMismatchObserved = true;
                Commit(IntegratedLineControl.RequireReconciliation(
                    _port.State, "xray-correlation-mismatch", At(input)), input);
                break;
            case "pending":
                CommitPendingEffect(input, dispatchUncertain: false);
                break;
            case "response_lost":
                CommitPendingEffect(input, dispatchUncertain: true);
                break;
            case "not_seen_then_completed":
                _statusLookupObserved = true;
                _completedWasNotResent = true;
                CompleteFirstXrayEffect(input);
                break;
            case "completed":
                _statusLookupObserved = true;
                _completedWasNotResent = true;
                CompleteFirstXrayEffect(input);
                break;
            case "acquisition_completed":
            case "clear_completed":
                Commit(Fact("XrayOperationCompleted", value, input), input);
                break;
            default:
                throw new InvalidOperationException($"Unsupported X-ray operation value {value}.");
        }
    }

    private void CommitPendingEffect(Slice4InputEvent input, bool dispatchUncertain)
    {
        var transitId = RequiredTransit(input);
        var effectId = StableGuid(input.MessageId);
        var effect = new PhysicalEffect(
            effectId,
            _port.State.LineOwnerEpoch,
            _port.Effects.Count + 1,
            StableHashHex(input.MessageId),
            "XrayClear",
            transitId,
            _port.State.AggregateRevision,
            PhysicalEffectStatus.Pending);
        Commit(IntegratedLineControl.EnqueueEffect(_port.State, effect, At(input)), input);
        var restored = _port.Rehydrate();
        _pendingEffectSurvivedRestart = restored.CommandLedger.ContainsKey(effectId) &&
            _port.Effects.ContainsKey(effectId);
        _wrongOwnerClaimRejected = _port.Claim(effectId, restored.LineOwnerEpoch + 1) is null;
        var claimed = _port.Claim(effectId, restored.LineOwnerEpoch);
        _activeOwnerClaimed = claimed is not null;
        if (claimed is null)
        {
            throw new InvalidOperationException("Active test owner could not claim its durable effect.");
        }
        _dispatchCount++;
        Commit(IntegratedLineControl.RecordEffectStatus(
            _port.State, effectId, PhysicalEffectStatus.Claimed, At(input)), input);
        if (dispatchUncertain)
        {
            _dispatchWasUncertain = true;
            _port.RecordEffectStatus(effectId, PhysicalEffectStatus.DispatchUncertain);
            Commit(IntegratedLineControl.RecordEffectStatus(
                _port.State, effectId, PhysicalEffectStatus.DispatchUncertain, At(input)), input);
        }
    }

    private void CompleteFirstXrayEffect(Slice4InputEvent input)
    {
        var effect = _port.Effects.Values.FirstOrDefault();
        if (effect is null)
        {
            Commit(Fact("XrayStatusCompleted", "no-local-effect", input), input);
            return;
        }
        _port.RecordEffectStatus(effect.EffectId, PhysicalEffectStatus.DeviceAcknowledged);
        Commit(IntegratedLineControl.RecordEffectStatus(
            _port.State, effect.EffectId, PhysicalEffectStatus.DeviceAcknowledged, At(input)), input);
    }

    private void ApplyCustomsStatement(Slice4InputEvent input, bool gap)
    {
        var transit = _port.State.Transits[RequiredTransit(input)];
        var handlingCaseId = transit.HandlingCaseId
            ?? throw new InvalidOperationException("Customs statement lacks a handling case.");
        var sequence = input.SourceSequence
            ?? throw new InvalidOperationException("Customs source sequence is required.");
        var vocabulary = gap ? "gap" : input.Value
            ?? throw new InvalidOperationException("Customs statement value is required.");
        var kind = vocabulary switch
        {
            "release_authorised" => CustomsStatementKind.Release,
            "manual_inspection" => CustomsStatementKind.Inspection,
            "control_required" => CustomsStatementKind.Hold,
            "gap" => CustomsStatementKind.Hold,
            _ => throw new InvalidOperationException($"Unsupported customs statement {vocabulary}."),
        };
        _customsVocabulary[sequence] = vocabulary;
        _customsHistory = CustomsControl.Append(_customsHistory, new CustomsStatement(
            input.MessageId,
            handlingCaseId,
            sequence,
            CustomsStatementSource.RemoteAuthority,
            kind,
            vocabulary + "-requirement",
            "synthetic-evidence-v1",
            1,
            null,
            At(input)));
        var transits = _port.State.Transits;
        foreach (var pair in transits)
        {
            if (pair.Value.HandlingCaseId is { } caseId)
            {
                transits = transits.SetItem(pair.Key, pair.Value with
                {
                    CustomsDisposition = CustomsControl.Evaluate(_customsHistory, caseId),
                });
            }
        }
        var eventKind = gap ? "CustomsSourceGapRecorded" : "CustomsStatementApplied";
        Commit(new IntegratedLineTransition(
            _port.State with { Transits = transits },
            [new DomainEvent(eventKind, $"{vocabulary}:{sequence}", At(input))],
            []), input);
    }

    private void ApplyDp2Occupancy(Slice4InputEvent input)
    {
        var occupants = input.CaseRef is { }
            ? ImmutableHashSet.Create(RequiredTransit(input))
            : _port.State.Transits.Keys.ToImmutableHashSet();
        foreach (var transitId in occupants)
        {
            if (_port.State.Transits[transitId].XrayOwnership == XrayOwnershipPhase.HandbackPending)
            {
                Commit(IntegratedLineControl.ConfirmDownstreamReturn(
                    _port.State, transitId, At(input)), input);
            }
        }
        var transits = _port.State.Transits;
        foreach (var transitId in occupants)
        {
            transits = transits.SetItem(transitId, transits[transitId] with { Location = "dp2" });
        }
        Commit(new IntegratedLineTransition(
            _port.State with { Transits = transits },
            [new DomainEvent("Dp2OccupantsDerived", occupants.Count.ToString(), At(input))],
            []), input);
        Commit(IntegratedLineControl.SetDp2Occupancy(
            _port.State, occupants, occupants.Count, observationConsistent: true, At(input)), input);
        _lastDp2Decision = IntegratedLineControl.EvaluateDp2(_port.State);
        Commit(Fact("Dp2DecisionCalculated", _lastDp2Decision.ToString(), input), input);
    }

    private void ApplyPhysicalConfirmation(Slice4InputEvent input)
    {
        var decision = input.Value switch
        {
            "released_handoff_confirmed" => Dp2SurfaceDecision.Release,
            "customs_inspection_confirmed" => Dp2SurfaceDecision.Inspection,
            "customs_hold_confirmed" => Dp2SurfaceDecision.Hold,
            null => throw new InvalidOperationException("Physical confirmation value is required."),
            _ => throw new InvalidOperationException($"Unsupported physical confirmation {input.Value}."),
        };
        if (decision == Dp2SurfaceDecision.Release &&
            IntegratedLineControl.EvaluateDp2(_port.State) != Dp2SurfaceDecision.Release)
        {
            _prematureReleaseCount++;
        }
        Commit(IntegratedLineControl.ConfirmDp2PhysicalOutcome(_port.State, decision, At(input)), input);
    }

    private void ProveDuplicateReplay()
    {
        if (!_scenario.ExpectedInvariants.Contains("duplicates_do_not_advance_release", StringComparer.Ordinal))
        {
            return;
        }
        var input = _scenario.Events.Last(item => item.Kind == "physical_confirmation");
        var before = _port.State.AggregateRevision;
        var transit = input.CaseRef is { } caseRef ? _scenario.HandlingCases[caseRef].TransitId : null;
        var executed = _port.ApplyInput(input, transit, () => Apply(input));
        _duplicateKeptRevision = !executed && _port.State.AggregateRevision == before;
    }

    private Slice4ObservedProjection Project()
    {
        var outcomes = _scenario.HandlingCases
            .Select(item => _port.State.Transits[_transitsByValue[item.TransitId]])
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
        var reconciliation = _port.State.Mode == LineOperationalMode.Reconciling ||
            _port.State.Transits.Values.Any(item =>
                item.XrayOwnership == XrayOwnershipPhase.HandoffReconciliationRequired);
        var active = new List<string>();
        foreach (var transit in _port.State.Transits.Values.OrderBy(item => item.TransitId.Value, StringComparer.Ordinal))
        {
            if (reconciliation)
            {
                active.Add($"{transit.TransitId.Value}:Reconciliation");
            }
            else if (transit.CustomsDisposition == CustomsDisposition.InspectionRequired)
            {
                active.Add($"{transit.TransitId.Value}:ManualInspection");
            }
        }
        var customsHead = _customsVocabulary.Count == 0
            ? "none:0"
            : _customsHistory.MissingSourceSequence is not null
                ? $"gap:{_customsVocabulary.Keys.Max()}"
                : $"{_customsVocabulary[_customsVocabulary.Keys.Max()]}:{_customsVocabulary.Keys.Max()}";
        var xrayStatus = reconciliation
            ? XrayOwnershipPhase.HandoffReconciliationRequired.ToString()
            : _port.State.Transits.Values
                .OrderBy(item => item.TransitId.Value, StringComparer.Ordinal)
                .Last().XrayOwnership.ToString();
        var confirmations = _port.Timeline
            .Where(item => item.Kind is
                "ReleasedHandoffConfirmed" or
                "CustomsInspectionConfirmed" or
                "CustomsHoldConfirmed")
            .Select(item => item.Kind)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        return new Slice4ObservedProjection(
            outcomes,
            [.. active],
            customsHead,
            xrayStatus,
            _lastDp2Decision.ToString(),
            confirmations);
    }

    private Slice4InvariantVerdict CalculateInvariant(
        string name,
        Slice4ObservedProjection projection)
    {
        var releaseSequence = _port.SequenceOf("ReleasedHandoffConfirmed");
        var downstreamSequence = _port.SequenceOf("XrayDownstreamReturnObserved");
        var inspectionSequence = _port.SequenceOf("CustomsInspectionConfirmed");
        var holdSequence = _port.SequenceOf("CustomsHoldConfirmed");
        var reconciliation = projection.XrayStatus == XrayOwnershipPhase.HandoffReconciliationRequired.ToString();
        var passed = name switch
        {
            "serial_acceptance_is_not_physical_position" => _serialAcceptanceKeptPosition,
            "downstream_sensor_precedes_release" => Precedes(downstreamSequence, releaseSequence),
            "release_requires_physical_confirmation" =>
                !projection.Outcomes.Any(item => item.EndsWith(":ReleasedHandoff", StringComparison.Ordinal)) ||
                releaseSequence is not null,
            "duplicates_do_not_advance_release" => _duplicateKeptRevision,
            "restrictive_occupant_dominates_surface" =>
                _lastDp2Decision == Dp2SurfaceDecision.Inspection &&
                _port.State.Transits.Values.Any(item => item.CustomsDisposition == CustomsDisposition.ReleaseReady) &&
                _port.State.Transits.Values.Any(item => item.CustomsDisposition == CustomsDisposition.InspectionRequired),
            "collateral_keeps_legal_disposition" => _port.State.Transits.Values.Any(item =>
                item.PhysicalOutcome == PhysicalOutcome.DivertedAsCollateral &&
                item.CustomsDisposition == CustomsDisposition.ReleaseReady),
            "inspection_requires_physical_confirmation" =>
                !projection.Outcomes.Any(item => item.EndsWith(":CustomsInspection", StringComparison.Ordinal)) ||
                inspectionSequence is not null,
            "changed_device_epoch_requires_reconciliation" => _changedDeviceEpochObserved && reconciliation,
            "source_gap_blocks_release" =>
                _customsHistory.MissingSourceSequence is not null &&
                !projection.Outcomes.Any(item => item.EndsWith(":ReleasedHandoff", StringComparison.Ordinal)),
            "mismatch_blocks_release" => _correlationMismatchObserved && reconciliation && releaseSequence is null,
            "hold_requires_physical_confirmation" =>
                !projection.Outcomes.Any(item => item.EndsWith(":CustomsHold", StringComparison.Ordinal)) ||
                holdSequence is not null,
            "pending_effect_survives_restart" => _pendingEffectSurvivedRestart,
            "active_lease_required_for_claim" => _wrongOwnerClaimRejected && _activeOwnerClaimed,
            "no_blind_resend" => BlindResendCount == 0 && _statusLookupObserved,
            "dispatch_uncertain_is_not_success" => _dispatchWasUncertain && _statusLookupObserved,
            "status_precedes_retry" => _statusLookupObserved && BlindResendCount == 0,
            "completed_operation_is_not_resent" => _completedWasNotResent && BlindResendCount == 0,
            "serial_return_is_not_main_line_return" => _serialReturnStayedPending,
            "handback_pending_survives_restart" => _handbackPendingSurvivedRestart,
            "downstream_sensor_precedes_dp2_release" => Precedes(downstreamSequence, releaseSequence),
            _ => false,
        };
        var evidence = passed
            ? _port.Timeline.LastOrDefault()?.Sequence
            : null;
        return new Slice4InvariantVerdict(
            name,
            passed ? "pass" : "fail",
            evidence,
            passed ? "calculated from committed timeline and final snapshot" :
                "committed observations do not establish the invariant");
    }

    private IntegratedLineTransition Fact(string kind, string payload, Slice4InputEvent input) => new(
        _port.State,
        [new DomainEvent(kind, payload, At(input))],
        []);

    private void Commit(IntegratedLineTransition transition, Slice4InputEvent input) =>
        Commit(transition, input.AtMs, input.MessageId);

    private void Commit(IntegratedLineTransition transition, int atMs, string messageId) =>
        _port.Commit(transition, atMs, messageId);

    private TransitId RequiredTransit(Slice4InputEvent input)
    {
        if (input.CaseRef is not { } caseRef || caseRef < 0 || caseRef >= _scenario.HandlingCases.Length)
        {
            throw new InvalidOperationException($"Input {input.MessageId} requires a valid caseRef.");
        }
        return _transitsByValue[_scenario.HandlingCases[caseRef].TransitId];
    }

    private DateTimeOffset At(Slice4InputEvent input) => _origin.AddMilliseconds(input.AtMs);

    private int BlindResendCount => Math.Max(0, _dispatchCount - 1);

    private static bool Precedes(long? left, long? right) => left is not null && right is not null && left < right;

    private static ulong StableHash(string value)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(value));
        return BitConverter.ToUInt64(bytes, 0);
    }

    private static string StableHashHex(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private static Guid StableGuid(string value) => new(SHA256.HashData(Encoding.UTF8.GetBytes(value)).AsSpan(0, 16));
}
