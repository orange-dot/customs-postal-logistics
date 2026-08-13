namespace CustomsPostalLogistics.LineHandling.Modbus;

public sealed record IntegratedModbusV3Options(string Host, int Port, TimeSpan OperationTimeout)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new ArgumentException("Integrated Modbus v3 host is required.", nameof(Host));
        }
        if (Port is <= 0 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port));
        }
        if (OperationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(OperationTimeout));
        }
    }
}
