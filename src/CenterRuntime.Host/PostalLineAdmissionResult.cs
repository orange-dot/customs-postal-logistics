using CustomsPostalLogistics.PostalSorting.Runtime;

namespace CenterRuntime.Host;

public sealed record PostalLineAdmissionResult(
    bool Accepted,
    string Code,
    PostalSortCase? Case);
