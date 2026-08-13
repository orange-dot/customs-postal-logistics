namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct RouteIntentId
{
    public RouteIntentId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("Route intent identity cannot be empty.", nameof(value));
        }

        Value = value;
    }

    public Guid Value { get; }
}
