namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed record LineControlOptions(
    int QueueCapacity,
    TimeSpan PollInterval,
    TimeSpan OperationTimeout)
{
    public static LineControlOptions SyntheticSlice1 { get; } = new(
        QueueCapacity: 64,
        PollInterval: TimeSpan.FromMilliseconds(50),
        OperationTimeout: TimeSpan.FromMilliseconds(200));

    public void Validate(TimeSpan watchdog)
    {
        if (QueueCapacity is < 1 or > 4096)
        {
            throw new ArgumentOutOfRangeException(nameof(QueueCapacity));
        }

        if (PollInterval <= TimeSpan.Zero || PollInterval > watchdog / 3)
        {
            throw new ArgumentOutOfRangeException(nameof(PollInterval));
        }

        if (OperationTimeout <= TimeSpan.Zero || OperationTimeout >= watchdog)
        {
            throw new ArgumentOutOfRangeException(nameof(OperationTimeout));
        }
    }
}
