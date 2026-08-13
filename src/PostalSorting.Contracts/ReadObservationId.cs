namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct ReadObservationId
{
    public ReadObservationId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("Read observation identity cannot be empty.", nameof(value));
        }

        Value = value;
    }

    public Guid Value { get; }
}
