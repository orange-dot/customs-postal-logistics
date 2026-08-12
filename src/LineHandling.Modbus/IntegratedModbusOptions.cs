namespace CustomsPostalLogistics.LineHandling.Modbus;

public sealed record IntegratedModbusOptions(
    string Host,
    int Port,
    byte UnitId,
    TimeSpan OperationTimeout)
{
    public void Validate()
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(Host);
        if (Port is <= 0 or > 65_535 || UnitId == 0 || OperationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentException("Integrated Modbus options are invalid.");
        }
    }
}
