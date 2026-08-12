namespace CustomsPostalLogistics.Shared.Contracts;

public readonly record struct TransitId
{
    public TransitId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Transit identity cannot be empty.", nameof(value));
        }

        Value = value.Trim();
    }

    public string Value { get; }

    public override string ToString() => Value;
}
