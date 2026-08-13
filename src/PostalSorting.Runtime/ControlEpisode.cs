namespace CustomsPostalLogistics.PostalSorting.Runtime;

public sealed record ControlEpisode(
    int Episode,
    string Kind,
    string Reason,
    DateTimeOffset OpenedAt,
    bool RetrievalRequired);
