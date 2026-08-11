using System.Collections.Immutable;
using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public static class ConveyorSignals
{
    public static readonly SignalId MotorRunRequest = new("motor_run_request");
    public static readonly SignalId DiverterExceptionRequest = new("diverter_exception_request");
    public static readonly SignalId EntrySensor = new("entry_sensor");
    public static readonly SignalId TrackingSensor = new("tracking_sensor");
    public static readonly SignalId ExitSensor = new("exit_sensor");
    public static readonly SignalId MotorRunningFeedback = new("motor_running_feedback");
    public static readonly SignalId DiverterExceptionFeedback = new("diverter_exception_feedback");
    public static readonly SignalId EmergencyStopActive = new("emergency_stop_active");
    public static readonly SignalId JamActive = new("jam_active");
    public static readonly SignalId WatchdogHeartbeat = new("watchdog_heartbeat");

    internal static ImmutableArray<SignalId> RequiredBooleanSignals { get; } =
    [
        MotorRunRequest,
        DiverterExceptionRequest,
        EntrySensor,
        TrackingSensor,
        ExitSensor,
        MotorRunningFeedback,
        DiverterExceptionFeedback,
        EmergencyStopActive,
        JamActive,
    ];
}
