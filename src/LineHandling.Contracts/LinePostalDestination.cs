namespace CustomsPostalLogistics.LineHandling.Contracts;

public readonly record struct LinePostalDestination
{
    public LinePostalDestination(ushort port, bool exceptionRoute)
    {
        if (port == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "Line postal destination port must be positive.");
        }

        Port = port;
        ExceptionRoute = exceptionRoute;
    }

    public ushort Port { get; }

    public bool ExceptionRoute { get; }
}
