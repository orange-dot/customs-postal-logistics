using System.Collections.Immutable;
using System.Threading.Channels;
using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed class LineController : ILineHandlingPort
{
    private readonly IConveyorFieldIo _fieldIo;
    private readonly ILineSnapshotStore _snapshotStore;
    private readonly ILineEventSink _eventSink;
    private readonly TimeProvider _timeProvider;
    private readonly LineControlOptions _options;
    private readonly Channel<MovementIntent> _intents;
    private LineState _state = new UninitializedLine();
    private long _observationSequence;
    private int _started;
    private int _operational;
    private int _ready;
    private LineRuntimeFaulted? _fault;

    public LineController(
        IConveyorFieldIo fieldIo,
        ILineSnapshotStore snapshotStore,
        ILineEventSink eventSink,
        TimeProvider timeProvider,
        LineControlOptions options)
    {
        _fieldIo = fieldIo;
        _snapshotStore = snapshotStore;
        _eventSink = eventSink;
        _timeProvider = timeProvider;
        _options = options;
        _intents = Channel.CreateBounded<MovementIntent>(new BoundedChannelOptions(options.QueueCapacity)
        {
            AllowSynchronousContinuations = false,
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true,
            SingleWriter = false,
        });
    }

    public bool IsReady => Volatile.Read(ref _ready) == 1 && Volatile.Read(ref _fault) is null;

    public PhysicalConfirmation? LastConfirmation { get; private set; }

    public LineState CurrentState => _state;

    public LineRuntimeStatus RuntimeStatus
    {
        get
        {
            if (Volatile.Read(ref _fault) is { } fault)
            {
                return fault;
            }

            return Volatile.Read(ref _operational) == 1
                ? new LineRuntimeOperational()
                : new LineRuntimeStarting();
        }
    }

    public SubmitMovementOutcome Submit(MovementIntent intent)
    {
        if (!IsReady)
        {
            return new LineUnavailable("line-not-ready");
        }

        return _intents.Writer.TryWrite(intent)
            ? new MovementQueued(intent.IntentId)
            : new LineBusy("movement-queue-full");
    }

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        await StartAsync(cancellationToken).ConfigureAwait(false);
        if (!IsOperational)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            await RunCycleAsync(cancellationToken).ConfigureAwait(false);
            await Task.Delay(_options.PollInterval, _timeProvider, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task StartAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _fault) is not null)
        {
            return;
        }

        if (Interlocked.Exchange(ref _started, 1) != 0)
        {
            return;
        }

        LoadLineSnapshotOutcome loaded;
        try
        {
            loaded = await _snapshotStore.LoadAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            Volatile.Write(ref _started, 0);
            throw;
        }
        catch
        {
            SetFault("snapshot-load-failed");
            throw;
        }

        var restored = loaded switch
        {
            LineSnapshotMissing => LineControl.Restore(null),
            LineSnapshotLoaded({ } snapshot) => LineControl.Restore(snapshot),
            LineSnapshotLoaded => new LineRestoreRejected("snapshot-loaded-null"),
            LineSnapshotRejected({ Length: > 0 } code) => new LineRestoreRejected(code),
            LineSnapshotRejected => new LineRestoreRejected("snapshot-rejection-code-missing"),
            null => new LineRestoreRejected("invalid-default-snapshot-load-outcome"),
        };
        switch (restored)
        {
            case LineRestored(var state) when state is null:
                SetFault("invalid-default-restored-line-state");
                break;
            case LineRestored(var state):
                _state = state;
                Volatile.Write(ref _operational, 1);
                SetReady();
                break;
            case LineRestoreRejected(var code):
                SetFault($"snapshot-restore-rejected:{code}");
                break;
            case null:
                SetFault("invalid-default-line-restore-outcome");
                break;
        }
    }

    public async Task RunCycleAsync(CancellationToken cancellationToken)
    {
        try
        {
            await RunCycleCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            SetFault("line-cycle-failed");
            throw;
        }
    }

    private async Task RunCycleCoreAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _started) == 0)
        {
            await StartAsync(cancellationToken).ConfigureAwait(false);
        }

        if (!IsOperational)
        {
            return;
        }

        var heartbeatSent = false;
        if (_state is ExecutingMovement)
        {
            await ApplyAsync(
                LineControl.Heartbeat(_state, _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
            heartbeatSent = true;
        }

        var sequence = Interlocked.Increment(ref _observationSequence);
        var correlationId = new CorrelationId($"center-observation-{sequence:D6}");
        var outcome = await ReadFieldStateAsync(correlationId, cancellationToken).ConfigureAwait(false);
        await ApplyAsync(
            LineControl.Observe(_state, outcome, _timeProvider.GetUtcNow()),
            cancellationToken).ConfigureAwait(false);

        if (LineControl.IsReady(_state) && _intents.Reader.TryRead(out var intent))
        {
            await ApplyAsync(
                LineControl.Accept(_state, intent, _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
        }

        if (_state is ExecutingMovement && !heartbeatSent)
        {
            await ApplyAsync(
                LineControl.Heartbeat(_state, _timeProvider.GetUtcNow()),
                cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task ApplyAsync(LineTransition transition, CancellationToken cancellationToken)
    {
        var previous = Describe(_state);
        if (!LineControl.IsReady(transition.State))
        {
            Volatile.Write(ref _ready, 0);
        }

        await SaveSnapshotAsync(transition.State, cancellationToken).ConfigureAwait(false);
        _state = transition.State;
        var current = Describe(_state);
        if (previous != current)
        {
            var intent = current.Intent ?? previous.Intent;
            await RecordEventAsync(
                new LineRuntimeEvent(
                    "line_state_changed",
                    intent?.CorrelationId ?? new CorrelationId("center-runtime-system"),
                    intent?.TransitId,
                    _timeProvider.GetUtcNow(),
                    ImmutableDictionary<string, string>.Empty
                        .Add("previousState", previous.State)
                        .Add("state", current.State)
                        .Add("progress", current.Progress ?? "none")
                        .Add("reason", current.Reason ?? "none")),
                cancellationToken).ConfigureAwait(false);
        }

        foreach (var effect in transition.Effects)
        {
            switch (effect)
            {
                case RuntimeEventRaised(var runtimeEvent):
                    await RecordEventAsync(runtimeEvent, cancellationToken).ConfigureAwait(false);
                    break;
                case ConfirmationRaised(var confirmation):
                    LastConfirmation = confirmation;
                    break;
                case FieldCommandRequested(var command):
                    var outcome = await WriteFieldCommandAsync(command, cancellationToken).ConfigureAwait(false);
                    await ApplyAsync(
                        LineControl.ApplyWriteOutcome(
                            _state,
                            command,
                            outcome,
                            _timeProvider.GetUtcNow()),
                        cancellationToken).ConfigureAwait(false);
                    break;
                case null:
                    await ApplyAsync(
                        LineControl.Observe(
                            _state,
                            default,
                            _timeProvider.GetUtcNow()),
                        cancellationToken).ConfigureAwait(false);
                    break;
            }
        }

        SetReady();
    }

    private bool IsOperational =>
        Volatile.Read(ref _operational) == 1 && Volatile.Read(ref _fault) is null;

    private void SetReady() => Volatile.Write(
        ref _ready,
        IsOperational && LineControl.IsReady(_state) ? 1 : 0);

    private void SetFault(string code)
    {
        Interlocked.CompareExchange(ref _fault, new LineRuntimeFaulted(code), null);
        Volatile.Write(ref _operational, 0);
        Volatile.Write(ref _ready, 0);
    }

    private async Task<ReadFieldStateOutcome> ReadFieldStateAsync(
        CorrelationId correlationId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _fieldIo.ReadStateAsync(correlationId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            SetFault("field-read-failed");
            throw;
        }
    }

    private async Task<FieldWriteOutcome> WriteFieldCommandAsync(
        FieldCommand command,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _fieldIo.WriteAsync(command, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            SetFault("field-write-failed");
            throw;
        }
    }

    private async Task SaveSnapshotAsync(LineState state, CancellationToken cancellationToken)
    {
        try
        {
            await _snapshotStore.SaveAsync(
                LineControl.ToSnapshot(state),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            SetFault("snapshot-save-failed");
            throw;
        }
    }

    private async Task RecordEventAsync(
        LineRuntimeEvent runtimeEvent,
        CancellationToken cancellationToken)
    {
        try
        {
            await _eventSink.RecordAsync(runtimeEvent, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
            SetFault("event-record-failed");
            throw;
        }
    }

    private static StateEvidence Describe(LineState state) => state switch
    {
        UninitializedLine => new StateEvidence("uninitialized", null, null, null),
        ReadyLine => new StateEvidence("ready", null, null, null),
        ExecutingMovement executing => new StateEvidence(
            "executing",
            ProgressName(executing.Progress),
            null,
            executing.Intent),
        ReconcilingLine reconciling => new StateEvidence(
            "reconciling",
            null,
            reconciling.Reason,
            reconciling.InterruptedIntent),
        StoppedLine stopped => new StateEvidence(
            "stopped",
            null,
            stopped.Reason,
            stopped.InterruptedIntent),
        null => new StateEvidence("invalid-default", null, "invalid-default-state", null),
    };

    private static string ProgressName(MovementProgress progress) => progress switch
    {
        MovementProgress.AwaitingDiverterFeedback => "awaiting-diverter-feedback",
        MovementProgress.AwaitingMotorFeedback => "awaiting-motor-feedback",
        MovementProgress.Tracking => "tracking",
        _ => "invalid-progress",
    };

    private sealed record StateEvidence(
        string State,
        string? Progress,
        string? Reason,
        MovementIntent? Intent);
}
