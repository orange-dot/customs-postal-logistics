using System.Collections.Immutable;
using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public static class LineControl
{
    public static RestoreLineOutcome Restore(LineSnapshot? snapshot) => snapshot switch
    {
        null => new LineRestored(new UninitializedLine()),
        { SchemaVersion: "1", ActiveIntent: not null } restored => new LineRestored(
            new ReconcilingLine(
                restored.ActiveIntent,
                null,
                "runtime-restarted",
                restored.NextCommandSequence)),
        { SchemaVersion: "1" } restored => new LineRestored(
            new ReconcilingLine(
                null,
                null,
                "runtime-restarted",
                restored.NextCommandSequence)),
        _ => new LineRestoreRejected("unsupported-snapshot-schema"),
    };

    public static LineTransition Accept(
        LineState state,
        MovementIntent intent,
        DateTimeOffset now) => state switch
    {
        ReadyLine ready => StartMovement(ready, intent, now),
        UninitializedLine => Unavailable(state, intent, "line-uninitialized", now),
        ExecutingMovement => Unavailable(state, intent, "line-busy", now),
        ReconcilingLine => Unavailable(state, intent, "line-reconciling", now),
        StoppedLine => Unavailable(state, intent, "line-stopped", now),
        null => Unavailable(
            new ReconcilingLine(null, null, "invalid-default-state", 1),
            intent,
            "invalid-default-state",
            now),
    };

    public static LineTransition Observe(
        LineState state,
        ReadFieldStateOutcome outcome,
        DateTimeOffset now) => outcome switch
    {
        FieldStateRead({ } snapshot) => ObserveSnapshot(state, snapshot, now),
        FieldStateRead => LosePhysicalTruth(state, "field-null-snapshot", now, requestStop: true),
        FieldStateTimedOut => LosePhysicalTruth(state, "field-read-timeout", now, requestStop: true),
        FieldStateDisconnected => LosePhysicalTruth(state, "field-disconnected", now, requestStop: false),
        FieldStateInvalidResponse(var code) => LosePhysicalTruth(state, $"field-invalid-response:{code}", now, requestStop: true),
        null => LosePhysicalTruth(state, "invalid-default-read-outcome", now, requestStop: true),
    };

    public static LineTransition Heartbeat(LineState state, DateTimeOffset now) => state switch
    {
        ExecutingMovement executing => new LineTransition(
            executing with { NextCommandSequence = executing.NextCommandSequence + 1 },
            Effects(
                new FieldCommandRequested(Command(
                    ConveyorSignals.WatchdogHeartbeat,
                    new RegisterFieldValue((ushort)(executing.NextCommandSequence & 0xffff)),
                    executing.NextCommandSequence,
                    executing.Intent.CorrelationId,
                    now)),
                new RuntimeEventRaised(Event("watchdog_heartbeat_requested", executing.Intent, now)))),
        UninitializedLine => NoEffects(state),
        ReadyLine => NoEffects(state),
        ReconcilingLine => NoEffects(state),
        StoppedLine => NoEffects(state),
        null => NoEffects(new ReconcilingLine(null, null, "invalid-default-state", 1)),
    };

    public static LineTransition ApplyWriteOutcome(
        LineState state,
        FieldCommand command,
        FieldWriteOutcome outcome,
        DateTimeOffset now) => outcome switch
    {
        FieldWriteAccepted => WithEvent(
            state,
            Event(
                "protocol_write_accepted",
                IntentOf(state),
                command.CorrelationId,
                now,
                ("signal", command.Signal.Value),
                ("sequence", command.Sequence.ToString()))),
        FieldWriteRejected(var code) => LosePhysicalTruth(state, $"field-write-rejected:{code}", now, requestStop: false),
        FieldWriteTimedOut => LosePhysicalTruth(state, "field-write-timeout", now, requestStop: false),
        FieldWriteDisconnected => LosePhysicalTruth(state, "field-write-disconnected", now, requestStop: false),
        FieldWriteInvalidResponse(var code) => LosePhysicalTruth(state, $"field-write-invalid-response:{code}", now, requestStop: false),
        null => LosePhysicalTruth(state, "invalid-default-write-outcome", now, requestStop: false),
    };

    public static LineSnapshot ToSnapshot(LineState state) => state switch
    {
        UninitializedLine => Snapshot("uninitialized", null, null, 1, null, "uninitialized"),
        ReadyLine ready => Snapshot(
            "ready", null, null, ready.NextCommandSequence, ready.Snapshot, null),
        ExecutingMovement executing => new LineSnapshot(
            "1",
            "executing",
            executing.Intent,
            executing.Progress,
            executing.NextCommandSequence,
            executing.LastSnapshot.ConnectionEpoch,
            executing.LastSnapshot.RestartCount,
            executing.EntrySeen,
            executing.TrackingSeen,
            executing.ExitSeen,
            null),
        ReconcilingLine reconciling => Snapshot(
            "reconciling",
            reconciling.InterruptedIntent,
            null,
            reconciling.NextCommandSequence,
            reconciling.LastSnapshot,
            reconciling.Reason),
        StoppedLine stopped => Snapshot(
            "stopped",
            stopped.InterruptedIntent,
            null,
            stopped.NextCommandSequence,
            stopped.Snapshot,
            stopped.Reason),
        null => Snapshot("reconciling", null, null, 1, null, "invalid-default-state"),
    };

    public static bool IsReady(LineState state) => state switch
    {
        ReadyLine => true,
        UninitializedLine => false,
        ExecutingMovement => false,
        ReconcilingLine => false,
        StoppedLine => false,
        null => false,
    };

    private static LineTransition ObserveSnapshot(
        LineState state,
        FieldStateSnapshot snapshot,
        DateTimeOffset now) => InterpretFieldState(snapshot) switch
    {
        InterpretedFieldState interpreted => ObserveInterpreted(state, interpreted, now),
        FieldStateSemanticsRejected(var code) => LosePhysicalTruth(
            state,
            code,
            now,
            requestStop: true,
            snapshot),
        null => LosePhysicalTruth(
            state,
            "invalid-default-field-interpretation",
            now,
            requestStop: true,
            snapshot),
    };

    private static LineTransition ObserveInterpreted(
        LineState state,
        InterpretedFieldState field,
        DateTimeOffset now)
    {
        var snapshot = field.Snapshot;
        if (field.EmergencyStopActive || field.JamActive)
        {
            var stopped = new StoppedLine(
                IntentOf(state),
                snapshot,
                field.EmergencyStopActive ? "emergency-stop" : "jam",
                NextSequence(state));
            return WithEvent(stopped, Event("line_stopped", IntentOf(state), SystemCorrelation(), now));
        }

        return state switch
        {
            UninitializedLine => WithEvent(
                new ReadyLine(snapshot, 1),
                Event("line_initialized", null, SystemCorrelation(), now)),
            ReadyLine ready => ObserveReady(ready, field, now),
            ExecutingMovement executing => ObserveExecuting(executing, field, now),
            ReconcilingLine reconciling => CompleteReconciliation(reconciling, field, now),
            StoppedLine stopped => CompleteStoppedReconciliation(stopped, field, now),
            null => WithEvent(
                new ReconcilingLine(null, snapshot, "invalid-default-state", 1),
                Event("reconciliation_started", null, SystemCorrelation(), now, ("reason", "invalid-default-state"))),
        };
    }

    private static LineTransition ObserveReady(
        ReadyLine ready,
        InterpretedFieldState field,
        DateTimeOffset now)
    {
        var snapshot = field.Snapshot;
        if (EpochChanged(ready.Snapshot, snapshot))
        {
            return new LineTransition(
                new ReadyLine(snapshot, ready.NextCommandSequence),
                Effects(
                    new RuntimeEventRaised(Event(
                        "reconciliation_started",
                        null,
                        SystemCorrelation(),
                        now,
                        ("reason", "field-restarted"))),
                    new RuntimeEventRaised(Event(
                        "reconciliation_completed",
                        null,
                        SystemCorrelation(),
                        now,
                        ("reason", "field-restart-with-idle-line")))));
        }

        return new LineTransition(new ReadyLine(snapshot, ready.NextCommandSequence), Effects(
            new RuntimeEventRaised(Event("field_state_observed", null, SystemCorrelation(), now))));
    }

    private static LineTransition ObserveExecuting(
        ExecutingMovement executing,
        InterpretedFieldState field,
        DateTimeOffset now)
    {
        var snapshot = field.Snapshot;
        if (EpochChanged(executing.LastSnapshot, snapshot))
        {
            var reconciling = new ReconcilingLine(
                executing.Intent,
                snapshot,
                "field-restarted",
                executing.NextCommandSequence + 1);
            return new LineTransition(reconciling, Effects(
                new RuntimeEventRaised(Event("reconciliation_started", executing.Intent, now, ("reason", "field-restarted"))),
                new FieldCommandRequested(Command(
                    ConveyorSignals.MotorRunRequest,
                    new BooleanFieldValue(false),
                    executing.NextCommandSequence,
                    executing.Intent.CorrelationId,
                    now))));
        }

        return executing.Progress switch
        {
            MovementProgress.AwaitingDiverterFeedback => ObserveDiverter(executing, field, now),
            MovementProgress.AwaitingMotorFeedback => ObserveMotor(executing, field, now),
            MovementProgress.Tracking => ObserveTracking(executing, field, now),
            _ => throw new InvalidOperationException("Unknown movement progress."),
        };
    }

    private static LineTransition ObserveDiverter(
        ExecutingMovement executing,
        InterpretedFieldState field,
        DateTimeOffset now)
    {
        var expected = executing.Intent.Destination == LineDestination.Exception;
        if (field.DiverterExceptionActive != expected)
        {
            return Observed(executing with { LastSnapshot = field.Snapshot }, now);
        }

        var next = executing with
        {
            LastSnapshot = field.Snapshot,
            Progress = MovementProgress.AwaitingMotorFeedback,
            NextCommandSequence = executing.NextCommandSequence + 1,
        };
        return WithCommand(
            next,
            Command(
                ConveyorSignals.MotorRunRequest,
                new BooleanFieldValue(true),
                executing.NextCommandSequence,
                executing.Intent.CorrelationId,
                now),
            Event("motor_start_requested", executing.Intent, now));
    }

    private static LineTransition ObserveMotor(
        ExecutingMovement executing,
        InterpretedFieldState field,
        DateTimeOffset now)
    {
        if (!field.MotorRunning)
        {
            return Observed(executing with { LastSnapshot = field.Snapshot }, now);
        }

        return WithEvent(
            executing with
            {
                LastSnapshot = field.Snapshot,
                Progress = MovementProgress.Tracking,
                EntrySeen = executing.EntrySeen || field.EntrySensorActive,
                TrackingSeen = executing.TrackingSeen || field.TrackingSensorActive,
                ExitSeen = executing.ExitSeen || field.ExitSensorActive,
            },
            Event("physical_action_observed", executing.Intent, now, ("signal", "motor_running_feedback")));
    }

    private static LineTransition ObserveTracking(
        ExecutingMovement executing,
        InterpretedFieldState field,
        DateTimeOffset now)
    {
        var entrySeen = executing.EntrySeen || field.EntrySensorActive;
        var trackingSeen = executing.TrackingSeen || field.TrackingSensorActive;
        var exitSeen = executing.ExitSeen || field.ExitSensorActive;
        var observed = executing with
        {
            LastSnapshot = field.Snapshot,
            EntrySeen = entrySeen,
            TrackingSeen = trackingSeen,
            ExitSeen = exitSeen,
        };

        if (!(entrySeen && trackingSeen && exitSeen))
        {
            return Observed(observed, now);
        }

        var eventId = new PhysicalEventId($"physical-{executing.Intent.IntentId.Value}");
        var confirmation = new PhysicalConfirmation(
            new ConfirmationId($"confirmation-{executing.Intent.IntentId.Value}"),
            executing.Intent.TransitId,
            executing.Intent.Destination,
            eventId,
            now);
        var ready = new ReadyLine(field.Snapshot, executing.NextCommandSequence + 1);
        return new LineTransition(ready, Effects(
            new RuntimeEventRaised(Event("physical_confirmation_emitted", executing.Intent, now, ("physicalEventId", eventId.Value))),
            new ConfirmationRaised(confirmation),
            new FieldCommandRequested(Command(
                ConveyorSignals.MotorRunRequest,
                new BooleanFieldValue(false),
                executing.NextCommandSequence,
                executing.Intent.CorrelationId,
                now))));
    }

    private static LineTransition CompleteReconciliation(
        ReconcilingLine reconciling,
        InterpretedFieldState field,
        DateTimeOffset now)
    {
        var snapshot = field.Snapshot;
        if (field.MotorRunning)
        {
            return new LineTransition(
                reconciling with { LastSnapshot = snapshot },
                Effects(new RuntimeEventRaised(Event(
                    "reconciliation_waiting",
                    reconciling.InterruptedIntent,
                    SystemCorrelation(reconciling.InterruptedIntent),
                    now,
                    ("reason", "motor-still-running")))));
        }

        var effects = reconciling.InterruptedIntent is null
            ? Effects(new RuntimeEventRaised(Event("reconciliation_completed", null, SystemCorrelation(), now)))
            : Effects(
                new RuntimeEventRaised(Event(
                    "movement_reconciliation_required",
                    reconciling.InterruptedIntent,
                    now,
                    ("reason", reconciling.Reason))),
                new RuntimeEventRaised(Event(
                    "reconciliation_completed",
                    reconciling.InterruptedIntent,
                    now)));
        return new LineTransition(
            new ReadyLine(snapshot, reconciling.NextCommandSequence),
            effects);
    }

    private static LineTransition CompleteStoppedReconciliation(
        StoppedLine stopped,
        InterpretedFieldState field,
        DateTimeOffset now) => CompleteReconciliation(
            new ReconcilingLine(
                stopped.InterruptedIntent,
                field.Snapshot,
                stopped.Reason,
                stopped.NextCommandSequence),
            field,
            now);

    private static LineTransition StartMovement(
        ReadyLine ready,
        MovementIntent intent,
        DateTimeOffset now)
    {
        var executing = new ExecutingMovement(
            intent,
            ready.Snapshot,
            MovementProgress.AwaitingDiverterFeedback,
            ready.NextCommandSequence + 1,
            EntrySeen: false,
            TrackingSeen: false,
            ExitSeen: false);
        return new LineTransition(executing, Effects(
            new RuntimeEventRaised(Event("movement_intent_accepted", intent, now)),
            new FieldCommandRequested(Command(
                ConveyorSignals.DiverterExceptionRequest,
                new BooleanFieldValue(intent.Destination == LineDestination.Exception),
                ready.NextCommandSequence,
                intent.CorrelationId,
                now))));
    }

    private static LineTransition LosePhysicalTruth(
        LineState state,
        string reason,
        DateTimeOffset now,
        bool requestStop,
        FieldStateSnapshot? snapshot = null)
    {
        var intent = IntentOf(state);
        var nextSequence = NextSequence(state);
        var reconciling = new ReconcilingLine(
            intent,
            snapshot ?? SnapshotOf(state),
            reason,
            requestStop ? nextSequence + 1 : nextSequence);
        var eventEffect = new RuntimeEventRaised(Event(
            "reconciliation_started",
            intent,
            SystemCorrelation(intent),
            now,
            ("reason", reason)));
        if (!requestStop)
        {
            return new LineTransition(reconciling, Effects(eventEffect));
        }

        return new LineTransition(reconciling, Effects(
            eventEffect,
            new FieldCommandRequested(Command(
                ConveyorSignals.MotorRunRequest,
                new BooleanFieldValue(false),
                nextSequence,
                SystemCorrelation(intent),
                now))));
    }

    private static LineTransition Unavailable(
        LineState state,
        MovementIntent intent,
        string reason,
        DateTimeOffset now) => new(
            state,
            Effects(new RuntimeEventRaised(Event("movement_intent_not_started", intent, now, ("reason", reason)))));

    private static LineTransition Observed(ExecutingMovement state, DateTimeOffset now) =>
        WithEvent(state, Event("field_state_observed", state.Intent, now));

    private static LineTransition WithCommand(
        LineState state,
        FieldCommand command,
        LineRuntimeEvent runtimeEvent) => new(
            state,
            Effects(new RuntimeEventRaised(runtimeEvent), new FieldCommandRequested(command)));

    private static LineTransition WithEvent(LineState state, LineRuntimeEvent runtimeEvent) =>
        new(state, Effects(new RuntimeEventRaised(runtimeEvent)));

    private static LineTransition NoEffects(LineState state) => new(state, ImmutableArray<LineEffect>.Empty);

    private static FieldCommand Command(
        SignalId signal,
        FieldValue value,
        long sequence,
        CorrelationId correlationId,
        DateTimeOffset now) => new(signal, value, sequence, correlationId, now);

    private static InterpretFieldStateOutcome InterpretFieldState(FieldStateSnapshot snapshot)
    {
        if (snapshot.Observations.IsDefaultOrEmpty)
        {
            return new FieldStateSemanticsRejected("field-state-empty");
        }

        var values = new Dictionary<SignalId, bool>();
        foreach (var signal in ConveyorSignals.RequiredBooleanSignals)
        {
            FieldObservation? found = null;
            foreach (var observation in snapshot.Observations)
            {
                if (observation is null)
                {
                    return new FieldStateSemanticsRejected("field-null-observation");
                }

                if (observation.Signal != signal)
                {
                    continue;
                }

                if (found is not null)
                {
                    return new FieldStateSemanticsRejected($"field-duplicate-signal:{signal.Value}");
                }

                found = observation;
            }

            if (found is null)
            {
                return new FieldStateSemanticsRejected($"field-missing-signal:{signal.Value}");
            }

            if (found.Connection != ConnectionState.Connected ||
                found.Quality != ObservationQuality.Fresh)
            {
                return new FieldStateSemanticsRejected("field-state-not-fresh");
            }

            switch (found.Value)
            {
                case BooleanFieldValue(var value):
                    values.Add(signal, value);
                    break;
                case RegisterFieldValue:
                    return new FieldStateSemanticsRejected($"field-invalid-signal-type:{signal.Value}");
                case null:
                    return new FieldStateSemanticsRejected($"field-default-signal-value:{signal.Value}");
            }
        }

        return new InterpretedFieldState(
            snapshot,
            values[ConveyorSignals.MotorRunRequest],
            values[ConveyorSignals.DiverterExceptionRequest],
            values[ConveyorSignals.EntrySensor],
            values[ConveyorSignals.TrackingSensor],
            values[ConveyorSignals.ExitSensor],
            values[ConveyorSignals.MotorRunningFeedback],
            values[ConveyorSignals.DiverterExceptionFeedback],
            values[ConveyorSignals.EmergencyStopActive],
            values[ConveyorSignals.JamActive]);
    }

    private static bool EpochChanged(FieldStateSnapshot previous, FieldStateSnapshot current) =>
        previous.ConnectionEpoch != current.ConnectionEpoch ||
        previous.RestartCount != current.RestartCount;

    private static MovementIntent? IntentOf(LineState state) => state switch
    {
        UninitializedLine => null,
        ReadyLine => null,
        ExecutingMovement executing => executing.Intent,
        ReconcilingLine reconciling => reconciling.InterruptedIntent,
        StoppedLine stopped => stopped.InterruptedIntent,
        null => null,
    };

    private static FieldStateSnapshot? SnapshotOf(LineState state) => state switch
    {
        UninitializedLine => null,
        ReadyLine ready => ready.Snapshot,
        ExecutingMovement executing => executing.LastSnapshot,
        ReconcilingLine reconciling => reconciling.LastSnapshot,
        StoppedLine stopped => stopped.Snapshot,
        null => null,
    };

    private static long NextSequence(LineState state) => state switch
    {
        UninitializedLine => 1,
        ReadyLine ready => ready.NextCommandSequence,
        ExecutingMovement executing => executing.NextCommandSequence,
        ReconcilingLine reconciling => reconciling.NextCommandSequence,
        StoppedLine stopped => stopped.NextCommandSequence,
        null => 1,
    };

    private static CorrelationId SystemCorrelation(MovementIntent? intent = null) =>
        intent?.CorrelationId ?? new CorrelationId("center-runtime-system");

    private static LineRuntimeEvent Event(
        string kind,
        MovementIntent? intent,
        DateTimeOffset now,
        params (string Key, string Value)[] payload) =>
        Event(kind, intent, SystemCorrelation(intent), now, payload);

    private static LineRuntimeEvent Event(
        string kind,
        MovementIntent? intent,
        CorrelationId correlationId,
        DateTimeOffset now,
        params (string Key, string Value)[] payload) => new(
            kind,
            correlationId,
            intent?.TransitId,
            now,
            payload.ToImmutableDictionary(item => item.Key, item => item.Value, StringComparer.Ordinal));

    private static ImmutableArray<LineEffect> Effects(params LineEffect[] effects) =>
        ImmutableArray.Create(effects);

    private static LineSnapshot Snapshot(
        string stateKind,
        MovementIntent? intent,
        MovementProgress? progress,
        long nextSequence,
        FieldStateSnapshot? field,
        string? reason) => new(
            "1",
            stateKind,
            intent,
            progress,
            nextSequence,
            field?.ConnectionEpoch,
            field?.RestartCount,
            false,
            false,
            false,
            reason);
}
