namespace CustomsPostalLogistics.LineHandling.Modbus;

public sealed record ModbusTcpOptions(
    string Host,
    int Port,
    byte UnitId,
    TimeSpan OperationTimeout)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new ArgumentException("Modbus host is required.", nameof(Host));
        }

        if (Port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port));
        }

        if (UnitId == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(UnitId));
        }

        if (OperationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(OperationTimeout));
        }
    }
}
