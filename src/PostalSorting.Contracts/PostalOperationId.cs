using System.Text;

namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct PostalOperationId
{
    public PostalOperationId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Postal operation identity is required.", nameof(value));
        }

        Value = value.Trim().Normalize(NormalizationForm.FormC);
    }

    public string Value { get; }
}
