namespace CenterRuntime.Postgres;

public enum PostalOperationDisposition
{
    Recorded,
    Replay,
    Conflict,
    NotFound,
    DeviceEpochChanged,
}
