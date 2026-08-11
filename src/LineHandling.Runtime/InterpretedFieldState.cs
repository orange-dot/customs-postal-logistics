using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

internal sealed record InterpretedFieldState(
    FieldStateSnapshot Snapshot,
    bool MotorRunRequested,
    bool DiverterExceptionRequested,
    bool EntrySensorActive,
    bool TrackingSensorActive,
    bool ExitSensorActive,
    bool MotorRunning,
    bool DiverterExceptionActive,
    bool EmergencyStopActive,
    bool JamActive);
