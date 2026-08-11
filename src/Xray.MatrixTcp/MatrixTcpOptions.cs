namespace CustomsPostalLogistics.Xray.MatrixTcp;

public sealed record MatrixTcpOptions(
    string Host,
    int Port,
    MatrixSubscriptionRole Role,
    int MaxFrameBytes,
    TimeSpan OperationTimeout)
{
    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(Host))
        {
            throw new ArgumentException("Matrix host is required.", nameof(Host));
        }
        if (Port is <= 0 or > 65_535)
        {
            throw new ArgumentOutOfRangeException(nameof(Port));
        }
        if (MaxFrameBytes is <= 0 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(MaxFrameBytes));
        }
        if (OperationTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(OperationTimeout));
        }
    }
}
