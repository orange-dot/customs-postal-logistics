using System.Text;

namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct LogicalSortDestination
{
    public LogicalSortDestination(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("Logical sort destination is required.", nameof(value));
        }

        Value = value.Trim().Normalize(NormalizationForm.FormC);
    }

    public string Value { get; }
}
