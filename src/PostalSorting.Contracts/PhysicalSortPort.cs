namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct PhysicalSortPort
{
    public PhysicalSortPort(ushort value)
    {
        if (value == 0)
        {
            throw new ArgumentOutOfRangeException(nameof(value), "Physical sort port must be positive.");
        }

        Value = value;
    }

    public ushort Value { get; }
}
