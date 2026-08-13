using CustomsPostalLogistics.PostalSorting.Contracts;

namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record SortPlanCanonicalForm(
    SortPlanDocument Document,
    string CanonicalJson,
    string Checksum);
