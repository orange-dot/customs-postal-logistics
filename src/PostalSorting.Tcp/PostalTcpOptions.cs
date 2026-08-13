namespace CustomsPostalLogistics.PostalSorting.Tcp;

public sealed record PostalTcpOptions(string Host, int Port, TimeSpan OperationTimeout)
{
    public const int MaximumBodyBytes = 64 * 1024;

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new ArgumentException("Postal TCP host is required.", nameof(Host));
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
