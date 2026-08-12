namespace CustomsPostalLogistics.Shared.Contracts;

public readonly record struct HandlingCaseId
{
    public HandlingCaseId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("Handling case identity cannot be empty.", nameof(value));
        }

        Value = value;
    }

    public Guid Value { get; }
}
