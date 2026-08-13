using System.Text;

namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct SortPlanVersion
{
    public SortPlanVersion(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Sort plan version is required.", nameof(value));
        }

        Value = value.Trim().Normalize(NormalizationForm.FormC);
    }

    public string Value { get; }
}
