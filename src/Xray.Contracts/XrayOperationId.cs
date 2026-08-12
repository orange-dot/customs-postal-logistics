namespace CustomsPostalLogistics.Xray.Contracts;

public readonly record struct XrayOperationId
{
    public XrayOperationId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("X-ray operation identity is required.", nameof(value));
        }
        Value = value.Trim();
    }

    public string Value { get; }
}
