using System.Text;

namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct SortPlanId
{
    public SortPlanId(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Sort plan identity is required.", nameof(value));
        }

        Value = value.Trim().Normalize(NormalizationForm.FormC);
    }

    public string Value { get; }
}
