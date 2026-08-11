namespace CustomsPostalLogistics.Xray.Serial;

public sealed record XraySerialOptions(
    XraySerialMode Mode,
    byte DeviceAddress,
    int MaxPayloadBytes,
    TimeSpan OperationTimeout)
{
    public void Validate()
    {
        if (Mode == XraySerialMode.Rs232 && DeviceAddress != 0)
        {
            throw new ArgumentException("RS-232 device address must be zero.");
        }
        if (Mode == XraySerialMode.Rs485 && DeviceAddress is 0 or > 247)
        {
            throw new ArgumentException("RS-485 device address must be between 1 and 247.");
        }
        if (MaxPayloadBytes is <= 0 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxPayloadBytes));
        }
        if (OperationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(OperationTimeout));
        }
    }
}
