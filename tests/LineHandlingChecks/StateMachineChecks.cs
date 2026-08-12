using System.Collections.Immutable;
using CenterRuntime.Host;
using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;

namespace LineHandlingChecks;

internal static class StateMachineChecks
{
    private static readonly DateTimeOffset Epoch = new(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public static async Task RunAsync()
    {
        NormalMovementRequiresPhysicalEvidence();
        HeartbeatPrecedesItsEvidenceEvent();
        FailureOutcomesFailClosed();
        InvalidFieldSemanticsFailClosed();
        RestartRequiresReconciliation();
        DefaultUnionsFailClosed();
        await StateChangesAreAttributedAsync();
        await BoundedQueueReportsBackpressureAsync();
        await RejectedSnapshotFaultsRuntimeAsync();
        await InfrastructureFaultsAreVisibleAsync();
        await CancellationIsPreservedAsync();
    }

    private static async Task StateChangesAreAttributedAsync()
    {
        var events = new InMemoryLineEventSink();
        var controller = new LineController(
            new StaticFieldIo(Snapshot()),
            new InMemoryLineSnapshotStore(),
            events,
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        await controller.RunCycleAsync(CancellationToken.None);
        var intent = Intent("state-evidence");
        Check.True(controller.Submit(intent) is MovementQueued, "state evidence intent must queue");
        await controller.RunCycleAsync(CancellationToken.None);

        var changed = events.Events.Last(runtimeEvent => runtimeEvent.Kind == "line_state_changed");
        Check.True(
            changed.CorrelationId == intent.CorrelationId &&
            changed.TransitId == intent.TransitId &&
            changed.Payload["previousState"] == "ready" &&
            changed.Payload["state"] == "executing" &&
            changed.Payload["progress"] == "awaiting-diverter-feedback",
            "predicted line-state evidence must retain state and movement attribution");
    }

    private static void HeartbeatPrecedesItsEvidenceEvent()
    {
        var executing = LineControl.Accept(
            new ReadyLine(Snapshot(), 1),
            Intent("heartbeat-order"),
            Epoch).State;
        var heartbeat = LineControl.Heartbeat(executing, Epoch.AddMilliseconds(50));
        Check.True(
            heartbeat.Effects is [FieldCommandRequested, RuntimeEventRaised],
            "watchdog command must precede evidence I/O in the imperative shell");
    }

    private static void NormalMovementRequiresPhysicalEvidence()
    {
        LineState state = new UninitializedLine();
        state = LineControl.Observe(state, new FieldStateRead(Snapshot()), Epoch).State;
        Check.Ready(state, "fresh startup snapshot must make the line ready");

        var intent = Intent("normal-1");
        var accepted = LineControl.Accept(state, intent, Epoch);
        var executing = Check.Executing(accepted.State, "movement must enter execution");
        Check.True(
            EffectChecks.Commands(accepted.Effects)
                .Any(command => command.Signal == ConveyorSignals.DiverterExceptionRequest),
            "movement must request the diverter before motor motion");

        var diverterCommand = EffectChecks.Commands(accepted.Effects).Single();
        var acknowledged = LineControl.ApplyWriteOutcome(
            executing,
            diverterCommand,
            new FieldWriteAccepted(),
            Epoch);
        Check.True(
            EffectChecks.Confirmations(acknowledged.Effects).Count == 0,
            "a Modbus write acknowledgement must never confirm movement");

        var diverterObserved = LineControl.Observe(
            acknowledged.State,
            new FieldStateRead(Snapshot()),
            Epoch.AddMilliseconds(100));
        var motorCommand = EffectChecks.Commands(diverterObserved.Effects).Single();
        state = LineControl.ApplyWriteOutcome(
            diverterObserved.State,
            motorCommand,
            new FieldWriteAccepted(),
            Epoch.AddMilliseconds(100)).State;

        state = LineControl.Observe(
            state,
            new FieldStateRead(Snapshot(motor: true, entry: true)),
            Epoch.AddMilliseconds(200)).State;
        state = LineControl.Observe(
            state,
            new FieldStateRead(Snapshot(motor: true, entry: true)),
            Epoch.AddMilliseconds(300)).State;
        state = LineControl.Observe(
            state,
            new FieldStateRead(Snapshot(motor: true, tracking: true)),
            Epoch.AddMilliseconds(400)).State;
        var completed = LineControl.Observe(
            state,
            new FieldStateRead(Snapshot(motor: true, exit: true)),
            Epoch.AddMilliseconds(500));
        Check.Ready(completed.State, "ordered sensor evidence must complete movement");
        var confirmation = EffectChecks.Confirmations(completed.Effects).Single();
        Check.True(
            confirmation.TransitId == intent.TransitId &&
            confirmation.ObservedDestination == LineDestination.Normal,
            "confirmation must retain transit and observed destination");
    }

    private static void FailureOutcomesFailClosed()
    {
        var ready = (LineState)new ReadyLine(Snapshot(), 1);
        foreach (var outcome in new ReadFieldStateOutcome[]
        {
            new FieldStateTimedOut(TimeSpan.FromMilliseconds(200)),
            new FieldStateDisconnected(),
            new FieldStateInvalidResponse("malformed"),
            new FieldStateRead(Snapshot(quality: ObservationQuality.Stale)),
            new FieldStateRead(Snapshot(quality: ObservationQuality.Unknown)),
            new FieldStateRead(Snapshot(quality: ObservationQuality.Invalid)),
        })
        {
            var transition = LineControl.Observe(ready, outcome, Epoch);
            Check.Reconciling(transition.State, "loss of physical truth must reconcile");
            Check.True(
                EffectChecks.Confirmations(transition.Effects).Count == 0,
                "loss of physical truth must not confirm");
        }

        var executing = LineControl.Accept(ready, Intent("failure-1"), Epoch).State;
        var command = new FieldCommand(
            ConveyorSignals.MotorRunRequest,
            new BooleanFieldValue(true),
            2,
            new CorrelationId("failure-1"),
            Epoch);
        foreach (var outcome in new FieldWriteOutcome[]
        {
            new FieldWriteRejected("device-failure"),
            new FieldWriteTimedOut(TimeSpan.FromMilliseconds(200)),
            new FieldWriteDisconnected(),
            new FieldWriteInvalidResponse("malformed"),
        })
        {
            var transition = LineControl.ApplyWriteOutcome(executing, command, outcome, Epoch);
            Check.Reconciling(transition.State, "every failed write outcome must reconcile");
        }
    }

    private static void InvalidFieldSemanticsFailClosed()
    {
        var baseline = Snapshot();
        var entry = baseline.Observations.Single(
            observation => observation.Signal == ConveyorSignals.EntrySensor);
        var entryIndex = baseline.Observations.IndexOf(entry);
        FieldValue defaultValue = default;
        var invalidSnapshots = new (FieldStateSnapshot Snapshot, string Reason)[]
        {
            (
                baseline with { Observations = baseline.Observations.RemoveAt(entryIndex) },
                "field-missing-signal:entry_sensor"),
            (
                baseline with
                {
                    Observations = baseline.Observations.Add(
                        entry with { Value = new BooleanFieldValue(true) }),
                },
                "field-duplicate-signal:entry_sensor"),
            (
                baseline with
                {
                    Observations = baseline.Observations.SetItem(
                        entryIndex,
                        entry with { Value = new RegisterFieldValue(1) }),
                },
                "field-invalid-signal-type:entry_sensor"),
            (
                baseline with
                {
                    Observations = baseline.Observations.SetItem(
                        entryIndex,
                        entry with { Value = defaultValue }),
                },
                "field-default-signal-value:entry_sensor"),
            (
                baseline with
                {
                    Observations = baseline.Observations.SetItem(entryIndex, null!),
                },
                "field-null-observation"),
        };

        foreach (var (snapshot, reason) in invalidSnapshots)
        {
            var transition = LineControl.Observe(
                new ReadyLine(baseline, 1),
                new FieldStateRead(snapshot),
                Epoch);
            var reconciling = Check.Reconciling(
                transition.State,
                "invalid semantic field state must reconcile");
            Check.True(
                reconciling.Reason == reason &&
                EffectChecks.Confirmations(transition.Effects).Count == 0,
                $"invalid semantic field state must remain explicit: {reason}");
        }

        var nullSnapshot = LineControl.Observe(
            new ReadyLine(baseline, 1),
            new FieldStateRead(null!),
            Epoch);
        var nullReconciliation = Check.Reconciling(
            nullSnapshot.State,
            "null field snapshot must reconcile");
        Check.True(
            nullReconciliation.Reason == "field-null-snapshot",
            "null field snapshot must retain its rejection reason");
    }

    private static void RestartRequiresReconciliation()
    {
        var ready = (LineState)new ReadyLine(Snapshot(), 1);
        var idleRestart = LineControl.Observe(
            ready,
            new FieldStateRead(Snapshot(connectionEpoch: 2, restartCount: 1)),
            Epoch.AddMilliseconds(50));
        var idleRestartEvents = EffectChecks.Events(idleRestart.Effects);
        Check.Ready(idleRestart.State, "an idle line may finish restart reconciliation immediately");
        Check.True(
            idleRestartEvents.Count == 2 &&
            idleRestartEvents[0].Kind == "reconciliation_started" &&
            idleRestartEvents[1].Kind == "reconciliation_completed",
            "an idle field restart must still make the reconciliation boundary explicit");

        var executing = LineControl.Accept(ready, Intent("restart-1"), Epoch).State;
        var restarted = LineControl.Observe(
            executing,
            new FieldStateRead(Snapshot(connectionEpoch: 2, restartCount: 1)),
            Epoch.AddMilliseconds(100));
        var reconciling = Check.Reconciling(restarted.State, "field restart must start reconciliation");
        Check.True(
            EffectChecks.Commands(restarted.Effects)
                .Any(command => command.Signal == ConveyorSignals.MotorRunRequest),
            "field restart must request a safe motor stop");
        var completed = LineControl.Observe(
            reconciling,
            new FieldStateRead(Snapshot(connectionEpoch: 2, restartCount: 1)),
            Epoch.AddMilliseconds(200));
        Check.Ready(completed.State, "fresh stopped state may complete reconciliation");
        Check.True(
            EffectChecks.Events(completed.Effects)
                .Any(runtimeEvent => runtimeEvent.Kind == "movement_reconciliation_required"),
            "interrupted movement must not be silently resumed");
    }

    private static void DefaultUnionsFailClosed()
    {
        LineState defaultState = default;
        var stateResult = LineControl.Accept(defaultState, Intent("default-state"), Epoch);
        Check.Reconciling(stateResult.State, "default line union must reconcile");

        ReadFieldStateOutcome defaultRead = default;
        var readResult = LineControl.Observe(new ReadyLine(Snapshot(), 1), defaultRead, Epoch);
        Check.Reconciling(readResult.State, "default read union must reconcile");

        FieldWriteOutcome defaultWrite = default;
        var command = new FieldCommand(
            ConveyorSignals.MotorRunRequest,
            new BooleanFieldValue(true),
            1,
            new CorrelationId("default-write"),
            Epoch);
        var writeResult = LineControl.ApplyWriteOutcome(
            new ReadyLine(Snapshot(), 1),
            command,
            defaultWrite,
            Epoch);
        Check.Reconciling(writeResult.State, "default write union must reconcile");
    }

    private static async Task BoundedQueueReportsBackpressureAsync()
    {
        var controller = new LineController(
            new StaticFieldIo(Snapshot()),
            new InMemoryLineSnapshotStore(),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            new LineControlOptions(2, TimeSpan.FromMilliseconds(100), TimeSpan.FromMilliseconds(200)));
        await controller.RunCycleAsync(CancellationToken.None);
        Check.True(controller.Submit(Intent("queued-1")) is MovementQueued, "first intent must queue");
        Check.True(controller.Submit(Intent("queued-2")) is MovementQueued, "second intent must queue");
        Check.True(controller.Submit(Intent("queued-3")) is LineBusy, "full bounded queue must report busy");
    }

    private static async Task RejectedSnapshotFaultsRuntimeAsync()
    {
        var unsupported = new LineSnapshot(
            "2",
            "unknown",
            null,
            null,
            1,
            null,
            null,
            false,
            false,
            false,
            null);
        var controller = new LineController(
            new StaticFieldIo(Snapshot()),
            new InMemoryLineSnapshotStore(unsupported),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);

        await controller.StartAsync(CancellationToken.None);

        AssertFault(
            controller,
            "snapshot-restore-rejected:unsupported-snapshot-schema",
            "unsupported persisted schema must fault startup");

        LoadLineSnapshotOutcome defaultLoad = default;
        var defaultOutcomeController = new LineController(
            new StaticFieldIo(Snapshot()),
            new FixedOutcomeSnapshotStore(defaultLoad),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        await defaultOutcomeController.StartAsync(CancellationToken.None);
        AssertFault(
            defaultOutcomeController,
            "snapshot-restore-rejected:invalid-default-snapshot-load-outcome",
            "default snapshot load union must fault startup");

        var nullLoadedController = new LineController(
            new StaticFieldIo(Snapshot()),
            new FixedOutcomeSnapshotStore(new LineSnapshotLoaded(null!)),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        await nullLoadedController.StartAsync(CancellationToken.None);
        AssertFault(
            nullLoadedController,
            "snapshot-restore-rejected:snapshot-loaded-null",
            "loaded-null snapshot outcome must fault startup");
    }

    private static async Task InfrastructureFaultsAreVisibleAsync()
    {
        var saveFailure = new LineController(
            new StaticFieldIo(Snapshot()),
            new SaveFailingSnapshotStore(),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        await ExpectIOExceptionAsync(
            () => saveFailure.RunCycleAsync(CancellationToken.None),
            "snapshot save failure was swallowed");
        AssertFault(saveFailure, "snapshot-save-failed", "snapshot save failure must fault runtime");
        Check.True(
            saveFailure.CurrentState is UninitializedLine,
            "unpersisted candidate state must not become current");

        var eventFailure = new LineController(
            new StaticFieldIo(Snapshot()),
            new InMemoryLineSnapshotStore(),
            new ThrowingEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        await ExpectIOExceptionAsync(
            () => eventFailure.RunCycleAsync(CancellationToken.None),
            "event write failure was swallowed");
        AssertFault(eventFailure, "event-record-failed", "event write failure must fault runtime");
        Check.True(
            eventFailure.CurrentState is ReadyLine && !eventFailure.IsReady,
            "persisted state may remain visible but must not report readiness after evidence failure");
        var faultedWorker = new CenterRuntimeWorker(eventFailure);
        Check.True(
            !faultedWorker.IsOperational && faultedWorker.StateName == "faulted:event-record-failed",
            "host readiness must expose controller fault independently of persisted line state");

        var readFailure = new LineController(
            new ThrowingReadFieldIo(),
            new InMemoryLineSnapshotStore(),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        await ExpectIOExceptionAsync(
            () => readFailure.RunCycleAsync(CancellationToken.None),
            "unexpected field read failure was swallowed");
        AssertFault(readFailure, "field-read-failed", "unexpected field read failure must fault runtime");

        var writeFailure = new LineController(
            new ThrowingWriteFieldIo(Snapshot()),
            new InMemoryLineSnapshotStore(),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        await writeFailure.RunCycleAsync(CancellationToken.None);
        Check.True(
            writeFailure.Submit(Intent("write-failure")) is MovementQueued,
            "write failure intent must queue before exercising the adapter");
        await ExpectIOExceptionAsync(
            () => writeFailure.RunCycleAsync(CancellationToken.None),
            "unexpected field write failure was swallowed");
        AssertFault(writeFailure, "field-write-failed", "unexpected field write failure must fault runtime");

        var loadFailure = new LineController(
            new StaticFieldIo(Snapshot()),
            new LoadFailingSnapshotStore(),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        await ExpectIOExceptionAsync(
            () => loadFailure.RunCycleAsync(CancellationToken.None),
            "snapshot load failure was swallowed");
        AssertFault(loadFailure, "snapshot-load-failed", "snapshot load failure must fault runtime");
    }

    private static async Task CancellationIsPreservedAsync()
    {
        var controller = new LineController(
            new CancellingFieldIo(),
            new InMemoryLineSnapshotStore(),
            new InMemoryLineEventSink(),
            TimeProvider.System,
            LineControlOptions.SyntheticSlice1);
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            await controller.RunCycleAsync(cancellation.Token);
            throw new InvalidOperationException("cancellation was swallowed");
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
        }

        Check.True(
            controller.RuntimeStatus is LineRuntimeStarting,
            "caller cancellation must not be converted into a runtime fault");
    }

    private static void AssertFault(LineController controller, string code, string message) =>
        Check.True(
            controller.RuntimeStatus is LineRuntimeFaulted(var actual) &&
            actual == code &&
            !controller.IsReady,
            message);

    private static async Task ExpectIOExceptionAsync(Func<Task> action, string message)
    {
        try
        {
            await action();
        }
        catch (IOException)
        {
            return;
        }

        throw new InvalidOperationException(message);
    }

    internal static FieldStateSnapshot Snapshot(
        ObservationQuality quality = ObservationQuality.Fresh,
        bool motor = false,
        bool diverter = false,
        bool entry = false,
        bool tracking = false,
        bool exit = false,
        bool emergencyStop = false,
        bool jam = false,
        ushort connectionEpoch = 1,
        ushort restartCount = 0)
    {
        var observations = ImmutableArray.Create(
            Observation(ConveyorSignals.MotorRunRequest, motor, quality),
            Observation(ConveyorSignals.DiverterExceptionRequest, diverter, quality),
            Observation(ConveyorSignals.EntrySensor, entry, quality),
            Observation(ConveyorSignals.TrackingSensor, tracking, quality),
            Observation(ConveyorSignals.ExitSensor, exit, quality),
            Observation(ConveyorSignals.MotorRunningFeedback, motor, quality),
            Observation(ConveyorSignals.DiverterExceptionFeedback, diverter, quality),
            Observation(ConveyorSignals.EmergencyStopActive, emergencyStop, quality),
            Observation(ConveyorSignals.JamActive, jam, quality));
        return new FieldStateSnapshot(observations, connectionEpoch, restartCount, Epoch);
    }

    internal static MovementIntent Intent(string id) => new(
        new MovementIntentId(id),
        new TransitId($"transit-{id}"),
        LineDestination.Normal,
        new CorrelationId($"correlation-{id}"),
        Epoch);

    private static FieldObservation Observation(
        SignalId signal,
        bool value,
        ObservationQuality quality) => new(
            signal,
            new BooleanFieldValue(value),
            quality,
            ConnectionState.Connected,
            1,
            Epoch);

    private sealed class StaticFieldIo(FieldStateSnapshot snapshot) : IConveyorFieldIo
    {
        public Task<ReadFieldStateOutcome> ReadStateAsync(
            CorrelationId correlationId,
            CancellationToken cancellationToken) =>
            Task.FromResult<ReadFieldStateOutcome>(new FieldStateRead(snapshot));

        public Task<FieldWriteOutcome> WriteAsync(
            FieldCommand command,
            CancellationToken cancellationToken) =>
            Task.FromResult<FieldWriteOutcome>(new FieldWriteAccepted());
    }

    private sealed class CancellingFieldIo : IConveyorFieldIo
    {
        public Task<ReadFieldStateOutcome> ReadStateAsync(
            CorrelationId correlationId,
            CancellationToken cancellationToken) =>
            Task.FromCanceled<ReadFieldStateOutcome>(cancellationToken);

        public Task<FieldWriteOutcome> WriteAsync(
            FieldCommand command,
            CancellationToken cancellationToken) =>
            Task.FromCanceled<FieldWriteOutcome>(cancellationToken);
    }

    private sealed class ThrowingReadFieldIo : IConveyorFieldIo
    {
        public Task<ReadFieldStateOutcome> ReadStateAsync(
            CorrelationId correlationId,
            CancellationToken cancellationToken) =>
            Task.FromException<ReadFieldStateOutcome>(new IOException("synthetic read failure"));

        public Task<FieldWriteOutcome> WriteAsync(
            FieldCommand command,
            CancellationToken cancellationToken) =>
            Task.FromResult<FieldWriteOutcome>(new FieldWriteAccepted());
    }

    private sealed class ThrowingWriteFieldIo(FieldStateSnapshot snapshot) : IConveyorFieldIo
    {
        public Task<ReadFieldStateOutcome> ReadStateAsync(
            CorrelationId correlationId,
            CancellationToken cancellationToken) =>
            Task.FromResult<ReadFieldStateOutcome>(new FieldStateRead(snapshot));

        public Task<FieldWriteOutcome> WriteAsync(
            FieldCommand command,
            CancellationToken cancellationToken) =>
            Task.FromException<FieldWriteOutcome>(new IOException("synthetic write failure"));
    }

    private sealed class SaveFailingSnapshotStore : ILineSnapshotStore
    {
        public Task<LoadLineSnapshotOutcome> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult<LoadLineSnapshotOutcome>(new LineSnapshotMissing());

        public Task SaveAsync(LineSnapshot snapshot, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("synthetic save failure"));
    }

    private sealed class LoadFailingSnapshotStore : ILineSnapshotStore
    {
        public Task<LoadLineSnapshotOutcome> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromException<LoadLineSnapshotOutcome>(new IOException("synthetic load failure"));

        public Task SaveAsync(LineSnapshot snapshot, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class FixedOutcomeSnapshotStore(LoadLineSnapshotOutcome outcome) : ILineSnapshotStore
    {
        public Task<LoadLineSnapshotOutcome> LoadAsync(CancellationToken cancellationToken) =>
            Task.FromResult(outcome);

        public Task SaveAsync(LineSnapshot snapshot, CancellationToken cancellationToken) =>
            Task.CompletedTask;
    }

    private sealed class ThrowingEventSink : ILineEventSink
    {
        public Task RecordAsync(LineRuntimeEvent runtimeEvent, CancellationToken cancellationToken) =>
            Task.FromException(new IOException("synthetic event failure"));
    }
}
