using System.Collections.Immutable;
using System.Text.Json;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;

namespace CenterRuntime.Postgres;

internal static class LineAggregateMapper
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static string ToJson(LineAggregate aggregate)
    {
        var dto = new LineAggregateDto(
            aggregate.LineId,
            aggregate.Mode,
            aggregate.Transits.Values.Select(ToDto).ToArray(),
            aggregate.SurfaceOccupancy.ToDictionary(
                pair => pair.Key,
                pair => pair.Value.Select(id => id.Value).ToArray(),
                StringComparer.Ordinal),
            aggregate.EquipmentHealth,
            aggregate.LastCoherentSnapshot,
            aggregate.CommandLedger.Values.ToArray(),
            aggregate.AggregateRevision,
            aggregate.LineOwnerEpoch);
        return JsonSerializer.Serialize(dto, JsonOptions);
    }

    public static LineAggregate FromJson(string json)
    {
        var dto = JsonSerializer.Deserialize<LineAggregateDto>(json, JsonOptions)
            ?? throw new InvalidOperationException("Persisted line snapshot is empty.");
        return new LineAggregate(
            dto.LineId,
            dto.Mode,
            dto.Transits.Select(FromDto).ToImmutableDictionary(transit => transit.TransitId),
            dto.SurfaceOccupancy.ToImmutableDictionary(
                pair => pair.Key,
                pair => pair.Value.Select(value => new TransitId(value)).ToImmutableHashSet(),
                StringComparer.Ordinal),
            dto.EquipmentHealth,
            dto.LastCoherentSnapshot,
            dto.CommandLedger.ToImmutableDictionary(entry => entry.EffectId),
            dto.AggregateRevision,
            dto.LineOwnerEpoch);
    }

    private static TransitDto ToDto(TransitState transit) => new(
        transit.TransitId.Value,
        transit.HandlingCaseId?.Value,
        transit.PostalItemIdentifier?.Scheme,
        transit.PostalItemIdentifier?.Value,
        transit.Route,
        transit.Location,
        transit.XrayOwnership,
        transit.UpstreamDepartureConfirmed,
        transit.XrayHandoffRecorded,
        transit.XrayReturnReady,
        transit.CustomsDisposition,
        transit.CustomsEpisode,
        transit.PhysicalOutcome);

    private static TransitState FromDto(TransitDto dto) => new(
        new TransitId(dto.TransitId),
        dto.HandlingCaseId is { } handlingCaseId ? new HandlingCaseId(handlingCaseId) : null,
        dto.PostalScheme is not null && dto.PostalValue is not null
            ? new PostalItemIdentifier(dto.PostalScheme, dto.PostalValue)
            : null,
        dto.Route,
        dto.Location,
        dto.XrayOwnership,
        dto.UpstreamDepartureConfirmed,
        dto.XrayHandoffRecorded,
        dto.XrayReturnReady,
        dto.CustomsDisposition,
        dto.CustomsEpisode,
        dto.PhysicalOutcome);

    private sealed record LineAggregateDto(
        string LineId,
        LineOperationalMode Mode,
        TransitDto[] Transits,
        Dictionary<string, string[]> SurfaceOccupancy,
        EquipmentHealth EquipmentHealth,
        CoherentLineSnapshot? LastCoherentSnapshot,
        CommandLedgerEntry[] CommandLedger,
        long AggregateRevision,
        long LineOwnerEpoch);

    private sealed record TransitDto(
        string TransitId,
        Guid? HandlingCaseId,
        string? PostalScheme,
        string? PostalValue,
        TransitRoute Route,
        string Location,
        XrayOwnershipPhase XrayOwnership,
        bool UpstreamDepartureConfirmed,
        bool XrayHandoffRecorded,
        bool XrayReturnReady,
        CustomsDisposition CustomsDisposition,
        int CustomsEpisode,
        PhysicalOutcome PhysicalOutcome);
}
