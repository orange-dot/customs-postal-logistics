using System.Text;

namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct PostalRoutingCode
{
    public PostalRoutingCode(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Postal routing code is required.", nameof(value));
        }

        Value = value.Trim().Normalize(NormalizationForm.FormC).ToUpperInvariant();
    }

    public string Value { get; }
}
