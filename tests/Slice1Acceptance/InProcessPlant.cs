using System.Collections.Immutable;
using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace Slice1Acceptance;

internal sealed class InProcessPlant(
    ManualTimeProvider clock,
    ComponentTimelineWriter timeline) : IConveyorFieldIo
{
    private const int WatchdogMs = 500;
    private bool _connected = true;
    private bool _stale;
    private bool _rejectMotorWrite;
    private bool _motorRequested;
    private bool _motorActual;
    private bool _diverterRequested;
    private bool _diverterActual;
    private ushort _connectionEpoch = 1;
    private ushort _restartCount;
    private int _unknownReads;
    private long _nowMs;
    private long _lastHeartbeatMs;
    private long _observationSequence;
    private SliceItem? _item;
    private double _positionMm;
    private (bool Entry, bool Tracking, bool Exit) _sensors;

    public Task<ReadFieldStateOutcome> ReadStateAsync(
        CorrelationId correlationId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_connected)
        {
            return Task.FromResult<ReadFieldStateOutcome>(new FieldStateDisconnected());
        }

        var quality = _stale
            ? ObservationQuality.Stale
            : _unknownReads > 0
                ? ObservationQuality.Unknown
                : ObservationQuality.Fresh;
        if (_unknownReads > 0 && !_stale)
        {
            _unknownReads--;
        }

        if (_stale)
        {
            timeline.Record("stale_read_returned", correlationId.Value);
        }

        var observedAt = clock.GetUtcNow();
        var sequence = Interlocked.Increment(ref _observationSequence);
        var observations = ImmutableArray.Create(
            Observation(ConveyorSignals.MotorRunRequest, _motorRequested, quality, sequence, observedAt),
            Observation(ConveyorSignals.DiverterExceptionRequest, _diverterRequested, quality, sequence, observedAt),
            Observation(ConveyorSignals.EntrySensor, _sensors.Entry, quality, sequence, observedAt),
            Observation(ConveyorSignals.TrackingSensor, _sensors.Tracking, quality, sequence, observedAt),
            Observation(ConveyorSignals.ExitSensor, _sensors.Exit, quality, sequence, observedAt),
            Observation(ConveyorSignals.MotorRunningFeedback, _motorActual, quality, sequence, observedAt),
            Observation(ConveyorSignals.DiverterExceptionFeedback, _diverterActual, quality, sequence, observedAt),
            Observation(ConveyorSignals.EmergencyStopActive, false, quality, sequence, observedAt),
            Observation(ConveyorSignals.JamActive, false, quality, sequence, observedAt));
        timeline.Record(
            "field_observed",
            correlationId.Value,
            payload: new Dictionary<string, object?> { ["quality"] = quality.ToString().ToLowerInvariant() });
        return Task.FromResult<ReadFieldStateOutcome>(new FieldStateRead(new FieldStateSnapshot(
            observations,
            _connectionEpoch,
            _restartCount,
            observedAt)));
    }

    public Task<FieldWriteOutcome> WriteAsync(
        FieldCommand command,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_connected)
        {
            return Task.FromResult<FieldWriteOutcome>(new FieldWriteDisconnected());
        }

        timeline.Record(
            "command_requested",
            command.CorrelationId.Value,
            payload: new Dictionary<string, object?> { ["signal"] = command.Signal.Value });
        if (command.Signal == ConveyorSignals.MotorRunRequest && _rejectMotorWrite)
        {
            timeline.Record(
                "write_rejected",
                command.CorrelationId.Value,
                payload: new Dictionary<string, object?> { ["signal"] = command.Signal.Value });
            return Task.FromResult<FieldWriteOutcome>(new FieldWriteRejected("device-failure"));
        }

        if (command.Signal == ConveyorSignals.MotorRunRequest)
        {
            var value = Boolean(command.RequestedValue);
            _motorRequested = value;
            _motorActual = value;
            if (value)
            {
                _lastHeartbeatMs = _nowMs;
            }
            timeline.Record(
                "actuator_changed",
                command.CorrelationId.Value,
                payload: new Dictionary<string, object?> { ["signal"] = command.Signal.Value, ["actual"] = value });
        }
        else if (command.Signal == ConveyorSignals.DiverterExceptionRequest)
        {
            var value = Boolean(command.RequestedValue);
            _diverterRequested = value;
            _diverterActual = value;
            timeline.Record(
                "actuator_changed",
                command.CorrelationId.Value,
                payload: new Dictionary<string, object?> { ["signal"] = command.Signal.Value, ["actual"] = value });
        }
        else if (command.Signal == ConveyorSignals.WatchdogHeartbeat)
        {
            _ = Register(command.RequestedValue);
            _lastHeartbeatMs = _nowMs;
        }
        else
        {
            return Task.FromResult<FieldWriteOutcome>(new FieldWriteInvalidResponse("unsupported-signal"));
        }

        timeline.Record(
            "protocol_result",
            command.CorrelationId.Value,
            payload: new Dictionary<string, object?> { ["signal"] = command.Signal.Value, ["outcome"] = "accepted" });
        return Task.FromResult<FieldWriteOutcome>(new FieldWriteAccepted());
    }

    public void Apply(SliceAction action)
    {
        var correlationId = $"scenario-{action.AtMs:D4}-{action.Kind}";
        switch (action.Kind)
        {
            case "inject_item":
                _item = action.Item ?? throw new InvalidDataException("inject_item requires item");
                _positionMm = 0;
                UpdateSensors(correlationId);
                timeline.Record(
                    "item_injected",
                    correlationId,
                    payload: new Dictionary<string, object?> { ["itemId"] = _item.Id });
                break;
            case "inject_fault":
                var fault = action.Fault ?? throw new InvalidDataException("inject_fault requires fault");
                if (fault.Kind == "stale_read")
                {
                    _stale = fault.Active;
                    if (!fault.Active)
                    {
                        _unknownReads = 1;
                    }
                }
                else if (fault.Kind == "rejected_write" && fault.Target == "motor_run_request")
                {
                    _rejectMotorWrite = fault.Active;
                }
                else
                {
                    throw new InvalidDataException("Unknown Slice 1 fault.");
                }

                timeline.Record(
                    "fault_changed",
                    correlationId,
                    payload: new Dictionary<string, object?> { ["kind"] = fault.Kind, ["active"] = fault.Active });
                break;
            case "set_connection_state":
                _connected = action.BoolValue ?? throw new InvalidDataException("connection action requires boolValue");
                if (_connected)
                {
                    _connectionEpoch++;
                    _unknownReads = 1;
                }
                timeline.Record(
                    "connection_state_changed",
                    correlationId,
                    payload: new Dictionary<string, object?> { ["connected"] = _connected, ["connectionEpoch"] = _connectionEpoch });
                break;
            case "restart_plant":
                _motorRequested = false;
                _motorActual = false;
                _diverterRequested = false;
                _diverterActual = false;
                _restartCount++;
                _unknownReads = 1;
                timeline.Record(
                    "plant_restarted",
                    correlationId,
                    payload: new Dictionary<string, object?> { ["restartCount"] = _restartCount, ["itemsPreserved"] = true });
                break;
            case "submit_movement":
                break;
            default:
                throw new InvalidDataException($"Unknown action {action.Kind}.");
        }
    }

    public void Advance(int durationMs)
    {
        _nowMs += durationMs;
        if (_motorActual && _nowMs - _lastHeartbeatMs >= WatchdogMs)
        {
            _motorActual = false;
            _motorRequested = false;
            timeline.Record("watchdog_expired", "virtual-watchdog");
            timeline.Record("safety_stop", "virtual-watchdog");
        }

        if (_motorActual && _item is not null)
        {
            _positionMm += _item.VelocityMmPerSecond * durationMs / 1000d;
            if (_positionMm >= 3000)
            {
                timeline.Record(
                    "item_exited",
                    "virtual-motion",
                    payload: new Dictionary<string, object?>
                    {
                        ["itemId"] = _item.Id,
                        ["exit"] = _diverterActual ? "exception" : "normal",
                    });
                _item = null;
            }
        }

        UpdateSensors("virtual-motion");
    }

    private void UpdateSensors(string correlationId)
    {
        var next = (
            Entry: Covers(100),
            Tracking: Covers(1500),
            Exit: Covers(2900));
        RecordEdge("entry", _sensors.Entry, next.Entry, correlationId);
        RecordEdge("tracking", _sensors.Tracking, next.Tracking, correlationId);
        RecordEdge("exit", _sensors.Exit, next.Exit, correlationId);
        _sensors = next;
    }

    private bool Covers(double sensor) =>
        _item is not null && _positionMm <= sensor && sensor <= _positionMm + _item.LengthMm;

    private void RecordEdge(string sensor, bool previous, bool next, string correlationId)
    {
        if (previous != next)
        {
            timeline.Record(
                "sensor_edge",
                correlationId,
                payload: new Dictionary<string, object?> { ["sensor"] = sensor, ["active"] = next });
        }
    }

    private static FieldObservation Observation(
        SignalId signal,
        bool value,
        ObservationQuality quality,
        long sequence,
        DateTimeOffset observedAt) => new(
            signal,
            new BooleanFieldValue(value),
            quality,
            ConnectionState.Connected,
            sequence,
            observedAt);

    private static bool Boolean(FieldValue value) => value switch
    {
        BooleanFieldValue(var result) => result,
        RegisterFieldValue => throw new InvalidDataException("Expected boolean field value."),
        null => throw new InvalidDataException("Default field value is invalid."),
    };

    private static ushort Register(FieldValue value) => value switch
    {
        RegisterFieldValue(var result) => result,
        BooleanFieldValue => throw new InvalidDataException("Expected register field value."),
        null => throw new InvalidDataException("Default field value is invalid."),
    };
}
