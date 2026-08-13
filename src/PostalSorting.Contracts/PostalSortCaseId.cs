namespace CustomsPostalLogistics.PostalSorting.Contracts;

public readonly record struct PostalSortCaseId
{
    public PostalSortCaseId(Guid value)
    {
        if (value == Guid.Empty)
        {
            throw new ArgumentException("Postal sort case identity cannot be empty.", nameof(value));
        }

        Value = value;
    }

    public Guid Value { get; }
}
