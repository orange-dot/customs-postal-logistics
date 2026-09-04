namespace CustomsPostalLogistics.Shared.Contracts;

public readonly record struct TransitId
{
    public const int MaximumLength = 128;

    public TransitId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Transit identity cannot be empty.", nameof(value));
        }

        var normalized = value.Trim();
        if (normalized.Length > MaximumLength)
        {
            throw new ArgumentException(
                $"Transit identity cannot exceed {MaximumLength} characters.",
                nameof(value));
        }

        Value = normalized;
    }

    public string Value { get; }

    public override string ToString() => Value;
}
