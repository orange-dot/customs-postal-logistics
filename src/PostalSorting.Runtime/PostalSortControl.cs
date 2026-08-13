using System.Collections.Immutable;
using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

internal sealed record AdmissionAccepted(PostalSortCase Case);
internal sealed record AdmissionRejected(string Code);
internal union AdmissionDecision(AdmissionAccepted, AdmissionRejected);

internal sealed record RouteSelected(PostalTransition Transition);
internal sealed record RouteSelectionRejected(string Code);
internal union RouteSelectionDecision(RouteSelected, RouteSelectionRejected);

internal sealed record DispatchAuthorized(PostalTransition Transition);
internal sealed record DispatchRejected(string Code);
internal union DispatchDecision(DispatchAuthorized, DispatchRejected);

public static class PostalSortControl
{
    public static PostalTransition RequireReconciliation(
        PostalSortCase state,
        string reason,
        DateTimeOffset at) => Reconcile(state, reason, at);

    public static PostalDecisionResult Admit(
        PostalAdmissionFacts facts,
        PostalSortCaseId caseId,
        RouteIntentId routeIntentId,
        DateTimeOffset at)
    {
        var decision = DecideAdmission(facts, caseId, routeIntentId, at);
        return decision switch
        {
            AdmissionAccepted accepted => new PostalDecisionResult(true, "admitted", accepted.Case, null),
            AdmissionRejected rejected => new PostalDecisionResult(false, rejected.Code, null, null),
            null => throw new InvalidOperationException("Invalid admission decision."),
        };
    }

    public static PostalDecisionResult SelectRoute(
        PostalSortCase state,
        RecognitionObservation observation,
        PostalPlanSelection selection,
        DateTimeOffset at)
    {
        var decision = DecideRoute(state, observation, selection, at);
        return decision switch
        {
            RouteSelected selected => new PostalDecisionResult(true, "route-selected", selected.Transition.Snapshot, selected.Transition),
            RouteSelectionRejected rejected => new PostalDecisionResult(false, rejected.Code, state, null),
            null => throw new InvalidOperationException("Invalid route selection decision."),
        };
    }

    public static PostalTransition RecordPrepareAccepted(
        PostalSortCase state,
        ulong postalDeviceEpoch,
        ulong sourceSequence,
        DateTimeOffset at)
    {
        if (state.RouteProgress != RouteProgress.PreparePending || sourceSequence <= state.LastPostalSourceSequence)
        {
            return Reconcile(state, "prepare-observation-invalid", at);
        }

        var next = state with
        {
            RouteProgress = RouteProgress.Prepared,
            ControllerSlotOccupied = true,
            PostalDeviceEpoch = postalDeviceEpoch,
            LastPostalSourceSequence = sourceSequence,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        return Transition(next, new PostalDomainEvent("PostalRoutePrepared", state.RouteIntentId.Value.ToString("D"), at));
    }

    public static PostalTransition RequestPhysicalEffect(
        PostalSortCase state,
        PostalEffectIdentity identity,
        DateTimeOffset at)
    {
        if (state.RouteProgress != RouteProgress.Prepared || state.ExpectedPort is null)
        {
            return Reconcile(state, "physical-effect-request-invalid", at);
        }

        var caseRevision = checked(state.AggregateRevision + 1);
        var effect = new PostalPhysicalEffect(
            identity.EffectId,
            identity.PayloadHash,
            state.Id,
            state.RouteIntentId,
            state.HandlingCaseId,
            state.TransitId,
            caseRevision,
            identity.OwnerEpoch,
            identity.CommandSequence,
            identity.ContractProfileId,
            identity.ContractProfileVersion,
            identity.ContractProfileDigest,
            identity.ExpectedSnapshotRevision,
            state.ExpectedPort.Value,
            state.IsExceptionRoute,
            PostalPhysicalEffectStatus.Pending);
        var next = state with
        {
            RouteProgress = RouteProgress.PhysicalEffectPending,
            AggregateRevision = caseRevision,
        };
        return new PostalTransition(
            next,
            [new PostalDomainEvent("PostalPhysicalEffectPending", identity.EffectId.ToString("D"), at)],
            [effect]);
    }

    public static PostalTransition RecordPrepareRejected(
        PostalSortCase state,
        ExceptionReason reason,
        DateTimeOffset at)
    {
        if (state.RouteProgress != RouteProgress.PreparePending ||
            reason is not (ExceptionReason.ControllerRejection or ExceptionReason.ControllerFault or ExceptionReason.FullChute))
        {
            return Reconcile(state, "prepare-rejection-invalid", at);
        }

        var next = state with
        {
            ExceptionReason = reason,
            RouteProgress = RouteProgress.ExceptionSelected,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        return Transition(next, new PostalDomainEvent("PostalPrepareRejected", reason.ToString(), at));
    }

    public static PostalTransition SelectExceptionAfterControllerFailure(
        PostalSortCase state,
        PhysicalSortPort exceptionPort,
        ExceptionReason reason,
        DateTimeOffset at)
    {
        if (state.RouteProgress != RouteProgress.ExceptionSelected ||
            reason is not (ExceptionReason.ControllerRejection or ExceptionReason.ControllerFault or ExceptionReason.FullChute))
        {
            return Reconcile(state, "controller-exception-selection-invalid", at);
        }
        var next = state with
        {
            ExceptionReason = reason,
            IsExceptionRoute = true,
            LogicalDestination = new LogicalSortDestination("exception"),
            ExpectedPort = exceptionPort,
            PinnedPlan = null,
            RouteProgress = RouteProgress.PreparePending,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        return Transition(next, new PostalDomainEvent("ControllerExceptionRouteSelected", exceptionPort.Value.ToString(), at));
    }

    public static PostalDecisionResult AuthorizeDispatch(
        PostalSortCase state,
        PostalPhysicalEffect pendingEffect,
        DispatchAuthorization authorization)
    {
        var decision = DecideDispatch(state, pendingEffect, authorization);
        return decision switch
        {
            DispatchAuthorized accepted => new PostalDecisionResult(true, "dispatch-authorized", accepted.Transition.Snapshot, accepted.Transition),
            DispatchRejected rejected => new PostalDecisionResult(false, rejected.Code, state, null),
            null => throw new InvalidOperationException("Invalid dispatch decision."),
        };
    }

    public static PostalTransition ObserveRestriction(PostalSortCase state, string reason, DateTimeOffset at)
    {
        if (state.ActiveRestriction)
        {
            return Transition(state, new PostalDomainEvent("PostalRestrictionReplayIgnored", reason, at));
        }

        var afterDispatch = state.RouteProgress is RouteProgress.DispatchAuthorized or
            RouteProgress.AwaitingReadback or RouteProgress.ControllerClearPending or RouteProgress.ControllerCleared;
        var episodes = afterDispatch
            ? state.ControlEpisodes.Add(new ControlEpisode(
                state.ControlEpisodes.Length + 1,
                "RetrievalRequired",
                reason,
                at,
                RetrievalRequired: true))
            : state.ControlEpisodes;
        var progress = afterDispatch
            ? state.RouteProgress
            : state.ControllerSlotOccupied ? RouteProgress.ControllerClearPending : RouteProgress.ExceptionSelected;
        var next = state with
        {
            ActiveRestriction = true,
            ExceptionReason = state.ExceptionReason == ExceptionReason.None ? ExceptionReason.ControllerRejection : state.ExceptionReason,
            RouteProgress = progress,
            ControlEpisodes = episodes,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        var kind = afterDispatch ? "PostalRetrievalRequired" : "PostalPositiveEffectPrevented";
        return Transition(next, new PostalDomainEvent(kind, reason, at));
    }

    public static PostalTransition ObservePhysicalReadback(
        PostalSortCase state,
        PostalPhysicalEffect effect,
        PlantReadback readback,
        DateTimeOffset at)
    {
        var mismatch = CorrelationMismatch(state, effect, readback);
        if (mismatch is not null)
        {
            return Reconcile(state with { ObservedPort = readback.ObservedPort }, mismatch, at);
        }

        var expectedConfirmation = effect.IsExceptionRoute
            ? readback.ExceptionRouteConfirmation && !readback.PlannedRouteConfirmation
            : readback.PlannedRouteConfirmation && !readback.ExceptionRouteConfirmation;
        if (!expectedConfirmation || readback.WrongRoute || readback.FullChute ||
            readback.OccupancyMismatch || readback.PlantFault)
        {
            var reason = readback.WrongRoute ? "wrong-route" :
                readback.FullChute ? "full-chute" :
                readback.OccupancyMismatch ? "occupancy-mismatch" :
                readback.PlantFault ? "plant-fault" : "confirmation-bit-mismatch";
            return Reconcile(state with { ObservedPort = readback.ObservedPort }, reason, at);
        }

        var physical = effect.IsExceptionRoute
            ? PostalPhysicalOutcome.ExceptionRouteConfirmed
            : PostalPhysicalOutcome.PlannedRouteConfirmed;
        var next = state with
        {
            ObservedPort = readback.ObservedPort,
            PhysicalOutcome = physical,
            RouteProgress = RouteProgress.ControllerClearPending,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        return Transition(next, new PostalDomainEvent(physical.ToString(), readback.ObservedPort.Value.ToString(), at));
    }

    public static PostalTransition RecordPlantAcknowledgement(
        PostalSortCase state,
        PostalPhysicalEffect effect,
        bool accepted,
        PhysicalSortPort acceptedPort,
        DateTimeOffset at)
    {
        if (state.RouteProgress != RouteProgress.DispatchAuthorized || effect.Status != PostalPhysicalEffectStatus.Claimed ||
            !accepted || acceptedPort != effect.ExpectedPort)
        {
            return Reconcile(state, "plant-acknowledgement-invalid", at);
        }

        var next = state with
        {
            RouteProgress = RouteProgress.AwaitingReadback,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        return Transition(next, new PostalDomainEvent("PostalPlantAcknowledged", effect.EffectId.ToString("D"), at));
    }

    public static PostalTransition RecordControllerCleared(
        PostalSortCase state,
        ulong postalDeviceEpoch,
        ulong sourceSequence,
        DateTimeOffset at)
    {
        if (state.RouteProgress != RouteProgress.ControllerClearPending ||
            state.PostalDeviceEpoch != postalDeviceEpoch ||
            sourceSequence <= state.LastPostalSourceSequence)
        {
            return Reconcile(state, "clear-observation-invalid", at);
        }

        var next = state with
        {
            RouteProgress = RouteProgress.ControllerCleared,
            ControllerSlotOccupied = false,
            LastPostalSourceSequence = sourceSequence,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        return Transition(next, new PostalDomainEvent("PostalControllerCleared", state.RouteIntentId.Value.ToString("D"), at));
    }

    private static AdmissionDecision DecideAdmission(
        PostalAdmissionFacts facts,
        PostalSortCaseId caseId,
        RouteIntentId routeIntentId,
        DateTimeOffset at)
    {
        if (!facts.HandlingCaseExists)
        {
            return new AdmissionRejected("handling-case-missing");
        }
        if (!facts.ReleasedHandoffConfirmed)
        {
            return new AdmissionRejected("released-handoff-not-confirmed");
        }
        if (!facts.PostalSurfaceOccupancyCoherent || facts.PostalSurfaceOccupantCount != 1 ||
            facts.PostalSurfaceOccupant != facts.TransitId)
        {
            return new AdmissionRejected("postal-surface-occupancy-incoherent");
        }
        if (facts.ActiveRestriction)
        {
            return new AdmissionRejected("active-restriction");
        }
        if (!facts.ControllerSlotReady)
        {
            return new AdmissionRejected("controller-capacity-one");
        }

        return new AdmissionAccepted(new PostalSortCase(
            caseId,
            facts.HandlingCaseId,
            facts.TransitId,
            facts.PostalIdentifier,
            routeIntentId,
            RecognitionOutcome.Pending,
            ExceptionReason.None,
            RouteProgress.NotSelected,
            PostalPhysicalOutcome.None,
            null,
            null,
            null,
            null,
            IsExceptionRoute: false,
            ActiveRestriction: false,
            ControllerSlotOccupied: true,
            PostalDeviceEpoch: 0,
            LastPostalSourceSequence: 0,
            AggregateRevision: 1,
            SourceLineRevision: facts.SourceAggregateRevision,
            RecognitionHistory: [],
            ControlEpisodes: [new ControlEpisode(1, "Admission", "released-handoff", at, RetrievalRequired: false)]));
    }

    private static RouteSelectionDecision DecideRoute(
        PostalSortCase state,
        RecognitionObservation observation,
        PostalPlanSelection selection,
        DateTimeOffset at)
    {
        if (state.RouteProgress != RouteProgress.NotSelected || state.RecognitionOutcome != RecognitionOutcome.Pending)
        {
            return new RouteSelectionRejected("recognition-already-decided");
        }
        if (observation.SourceSequence <= state.LastPostalSourceSequence)
        {
            return new RouteSelectionRejected("postal-source-sequence-stale");
        }

        var reason = RecognitionReason(state, observation, selection);
        var recognized = observation.Outcome == RecognitionOutcome.Recognized && reason == ExceptionReason.None;
        var plan = recognized ? selection.Plan : null;
        var expectedPort = recognized ? plan!.PhysicalPort : selection.ExceptionPort;
        var logical = recognized ? plan!.LogicalDestination : new LogicalSortDestination("exception");
        var history = state.RecognitionHistory.Add(new RecognitionHistoryItem(
            observation.ObservationId,
            observation.Outcome,
            reason,
            observation.PostalDeviceEpoch,
            observation.SourceSequence,
            observation.SourceTime));
        var next = state with
        {
            RecognitionOutcome = observation.Outcome,
            ExceptionReason = reason,
            RouteProgress = RouteProgress.PreparePending,
            PinnedPlan = plan,
            LogicalDestination = logical,
            ExpectedPort = expectedPort,
            IsExceptionRoute = !recognized,
            PostalDeviceEpoch = observation.PostalDeviceEpoch,
            LastPostalSourceSequence = observation.SourceSequence,
            RecognitionHistory = history,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        var kind = recognized ? "PlannedPostalRouteSelected" : "ExceptionPostalRouteSelected";
        return new RouteSelected(Transition(next, new PostalDomainEvent(kind, expectedPort.Value.ToString(), at)));
    }

    private static ExceptionReason RecognitionReason(
        PostalSortCase state,
        RecognitionObservation observation,
        PostalPlanSelection selection)
    {
        if (observation.Outcome == RecognitionOutcome.NoRead)
        {
            return ExceptionReason.NoRead;
        }
        if (observation.Outcome == RecognitionOutcome.Ambiguous)
        {
            return ExceptionReason.Ambiguous;
        }
        if (observation.Outcome == RecognitionOutcome.TimedOut)
        {
            return ExceptionReason.TimedOut;
        }
        if (observation.Outcome == RecognitionOutcome.IdentityMismatch ||
            observation.ObservedIdentifier != state.PostalIdentifier)
        {
            return ExceptionReason.IdentityMismatch;
        }
        if (observation.Outcome != RecognitionOutcome.Recognized)
        {
            return ExceptionReason.ControllerFault;
        }
        if (selection.Plan is null)
        {
            return ExceptionReason.MissingPlan;
        }
        if (selection.Plan.Status == SortPlanStatus.Revoked)
        {
            return ExceptionReason.RevokedPlan;
        }
        if (selection.At < selection.Plan.EffectiveFrom || selection.At >= selection.Plan.ExpiresAt)
        {
            return ExceptionReason.ExpiredPlan;
        }
        if (!string.Equals(selection.Plan.TopologyDigest, selection.CurrentTopologyDigest, StringComparison.Ordinal))
        {
            return ExceptionReason.TopologyMismatch;
        }
        if (observation.RoutingCode is null || observation.RoutingCode != selection.Plan.RoutingCode)
        {
            return ExceptionReason.UnknownRoutingCode;
        }
        return ExceptionReason.None;
    }

    private static DispatchDecision DecideDispatch(
        PostalSortCase state,
        PostalPhysicalEffect effect,
        DispatchAuthorization authorization)
    {
        if (!authorization.LeaseValid || authorization.ExpectedOwnerEpoch != authorization.CurrentOwnerEpoch ||
            effect.OwnerEpoch != authorization.CurrentOwnerEpoch)
        {
            return new DispatchRejected("owner-lease-invalid");
        }
        if (state.ActiveRestriction || authorization.ActiveRestriction)
        {
            return new DispatchRejected("active-restriction");
        }
        if (state.AggregateRevision != authorization.ExpectedCaseRevision || effect.CaseRevision != state.AggregateRevision)
        {
            return new DispatchRejected("case-revision-conflict");
        }
        if (state.RouteProgress != RouteProgress.PhysicalEffectPending || effect.Status != PostalPhysicalEffectStatus.Pending)
        {
            return new DispatchRejected("effect-not-pending");
        }
        if (state.PinnedPlan is not null &&
            (!authorization.PlanPublished ||
             state.PinnedPlan.Status != SortPlanStatus.Published ||
             authorization.At < state.PinnedPlan.EffectiveFrom || authorization.At >= state.PinnedPlan.ExpiresAt ||
             !string.Equals(state.PinnedPlan.TopologyDigest, authorization.CurrentTopologyDigest, StringComparison.Ordinal)))
        {
            return new DispatchRejected("pinned-plan-invalid");
        }

        var claimed = effect with { Status = PostalPhysicalEffectStatus.Claimed };
        var next = state with
        {
            RouteProgress = RouteProgress.DispatchAuthorized,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        return new DispatchAuthorized(new PostalTransition(
            next,
            [new PostalDomainEvent("PostalDispatchAuthorized", effect.EffectId.ToString("D"), authorization.At)],
            [claimed]));
    }

    private static string? CorrelationMismatch(
        PostalSortCase state,
        PostalPhysicalEffect effect,
        PlantReadback readback)
    {
        if (readback.ExpectedHandlingCaseId != state.HandlingCaseId ||
            readback.ExpectedTransitId != state.TransitId ||
            readback.PostalSortCaseId != state.Id ||
            readback.RouteIntentId != state.RouteIntentId ||
            readback.CaseRevision != effect.CaseRevision ||
            readback.OwnerEpoch != effect.OwnerEpoch ||
            readback.CommandSequence != effect.CommandSequence ||
            readback.EffectId != effect.EffectId ||
            !string.Equals(readback.EffectHash, EffectHash(effect), StringComparison.Ordinal) ||
            !string.Equals(readback.PayloadHash, effect.PayloadHash, StringComparison.Ordinal) ||
            !string.Equals(readback.ContractProfileId, effect.ContractProfileId, StringComparison.Ordinal) ||
            readback.ContractProfileVersion != effect.ContractProfileVersion ||
            !string.Equals(readback.ContractProfileDigest, effect.ContractProfileDigest, StringComparison.Ordinal))
        {
            return "correlation-tuple-mismatch";
        }
        if (readback.PlantDeviceEpoch != readback.CommandPlantDeviceEpoch)
        {
            return "plant-device-epoch-changed";
        }
        if (readback.SnapshotSequence <= readback.CommandSnapshotSequence)
        {
            return "snapshot-not-newer-than-command";
        }
        if (readback.DerivedOccupantCount != 1 || readback.DerivedOccupant != state.TransitId)
        {
            return "derived-occupant-mismatch";
        }
        if (readback.ExpectedPort != effect.ExpectedPort || readback.ObservedPort != effect.ExpectedPort)
        {
            return "physical-port-mismatch";
        }
        return null;
    }

    public static string EffectHash(PostalPhysicalEffect effect) =>
        $"{effect.EffectId:D}:{effect.PayloadHash}:{effect.OwnerEpoch}:{effect.CommandSequence}";

    private static PostalTransition Reconcile(PostalSortCase state, string reason, DateTimeOffset at)
    {
        var next = state with
        {
            ExceptionReason = ReconciliationReason(state.ExceptionReason, reason),
            PhysicalOutcome = PostalPhysicalOutcome.ReconciliationRequired,
            AggregateRevision = checked(state.AggregateRevision + 1),
        };
        return Transition(next, new PostalDomainEvent("PostalReconciliationRequired", reason, at));
    }

    private static ExceptionReason ReconciliationReason(ExceptionReason current, string reason)
    {
        if (reason is "wrong-route" or "physical-port-mismatch")
        {
            return ExceptionReason.WrongRoute;
        }
        if (reason == "full-chute")
        {
            return ExceptionReason.FullChute;
        }
        if (reason is "derived-occupant-mismatch" or "occupancy-mismatch" or
            "correlation-tuple-mismatch" or "snapshot-not-newer-than-command")
        {
            return ExceptionReason.OccupancyMismatch;
        }
        if (reason is "plant-fault" or "confirmation-bit-mismatch" or "plant-device-epoch-changed")
        {
            return ExceptionReason.PlantFault;
        }
        return current;
    }

    private static PostalTransition Transition(PostalSortCase state, PostalDomainEvent domainEvent) =>
        new(state, [domainEvent], []);
}
