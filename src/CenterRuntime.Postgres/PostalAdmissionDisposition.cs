namespace CenterRuntime.Postgres;

public enum PostalAdmissionDisposition
{
    Admitted,
    Idempotent,
    Conflict,
    PrerequisiteRejected,
    ControllerOccupied,
}
