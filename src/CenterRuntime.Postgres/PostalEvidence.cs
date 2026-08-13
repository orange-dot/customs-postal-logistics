namespace CenterRuntime.Postgres;

public sealed record PostalEvidence(
    PostalDurableProjection Projection,
    IReadOnlyList<PostalDurableEvent> Timeline);
