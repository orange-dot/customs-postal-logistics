using System.Collections.Immutable;
using System.Net.Http.Json;
using System.Text.Json;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;

namespace CenterRuntime.Host;

public union RegistrationLookupOutcome(
    RegistrationLookupCompleted,
    RegistrationLookupConflict,
    RegistrationLookupUnavailable,
    RegistrationLookupInvalid);

public sealed record RegistrationLookupCompleted(RegistrationBatchResult Result, string MessageId, string RequestHash);

public sealed record RegistrationLookupConflict;

public sealed record RegistrationLookupUnavailable;

public sealed record RegistrationLookupInvalid(string Code);

public sealed class RegistrationClient(HttpClient client)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public async Task<RegistrationLookupOutcome> LookupAsync(
        string requestId,
        long sourceRevision,
        DateTimeOffset snapshotTime,
        IReadOnlyList<PostalItemIdentifier> candidates,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(requestId) || sourceRevision <= 0 || candidates.Count is 0 or > 4)
        {
            return new RegistrationLookupInvalid("invalid-batch-request");
        }
        var request = new RegistrationRequest(
            requestId,
            checked((ulong)sourceRevision),
            snapshotTime.ToString("O"),
            candidates.Select(candidate => new RegistrationIdentity(candidate.Scheme, candidate.Value)).ToArray());
        try
        {
            using var response = await client.PostAsJsonAsync(
                "/v1/registration/batch-lookup",
                request,
                JsonOptions,
                cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.Conflict)
            {
                return new RegistrationLookupConflict();
            }
            if (!response.IsSuccessStatusCode)
            {
                return new RegistrationLookupUnavailable();
            }
            var body = await response.Content.ReadFromJsonAsync<RegistrationResponse>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            if (body is null || body.ContractVersion != "synthetic-registration-v1" ||
                body.SourceRevision != (ulong)sourceRevision ||
                !DateTimeOffset.TryParse(body.SnapshotTime, out var returnedSnapshot) ||
                returnedSnapshot != snapshotTime)
            {
                return new RegistrationLookupInvalid("incoherent-registration-response");
            }

            var statuses = body.FieldStatuses.ToImmutableDictionary(
                status => status.Field,
                status => ParseStatus(status.Status),
                StringComparer.Ordinal);
            var route = ParseDecision(body.ApplicationDecision);
            var candidateResults = candidates.Select((candidate, index) => new RegistrationCandidate(
                new TransitId($"registration-{sourceRevision}-{index}"),
                FindHandlingCase(body.AliasGroups, candidate),
                FindAliases(body.AliasGroups, candidate),
                statuses,
                route)).ToImmutableArray();
            var result = new RegistrationBatchResult(
                sourceRevision,
                returnedSnapshot,
                body.Freshness == "fresh" ? returnedSnapshot + TimeSpan.FromMinutes(1) : returnedSnapshot,
                candidateResults);
            return new RegistrationLookupCompleted(result, body.MessageId, body.CanonicalRequestHash);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException)
        {
            return new RegistrationLookupUnavailable();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException)
        {
            return new RegistrationLookupInvalid("invalid-registration-payload");
        }
    }

    private static RegistrationFieldStatus ParseStatus(string status) => status switch
    {
        "present" => RegistrationFieldStatus.Present,
        "absent" => RegistrationFieldStatus.Absent,
        "invalid" => RegistrationFieldStatus.Invalid,
        "conflicting" => RegistrationFieldStatus.Conflicting,
        "corrected" => RegistrationFieldStatus.Corrected,
        _ => throw new InvalidOperationException($"Unsupported registration field status {status}."),
    };

    private static TransitRoute ParseDecision(string decision) => decision switch
    {
        "clear" => TransitRoute.ImportContinuation,
        "outward" => TransitRoute.Outward,
        "not_ready" => TransitRoute.Rework,
        "unidentified" => TransitRoute.Unidentified,
        "ambiguous" => TransitRoute.ManualHandling,
        _ => throw new InvalidOperationException($"Unsupported registration decision {decision}."),
    };

    private static HandlingCaseId? FindHandlingCase(
        RegistrationAliasGroup[] groups,
        PostalItemIdentifier candidate)
    {
        var group = groups.FirstOrDefault(candidateGroup => candidateGroup.Aliases.Any(alias =>
            new PostalItemIdentifier(alias.Scheme, alias.Value) == candidate));
        return group is null ? null : new HandlingCaseId(Guid.Parse(group.HandlingCaseId));
    }

    private static ImmutableArray<PostalItemIdentifier> FindAliases(
        RegistrationAliasGroup[] groups,
        PostalItemIdentifier candidate)
    {
        var group = groups.FirstOrDefault(candidateGroup => candidateGroup.Aliases.Any(alias =>
            new PostalItemIdentifier(alias.Scheme, alias.Value) == candidate));
        return group is null
            ? [candidate]
            : group.Aliases.Select(alias => new PostalItemIdentifier(alias.Scheme, alias.Value)).ToImmutableArray();
    }

    private sealed record RegistrationRequest(
        string RequestId,
        ulong SourceRevision,
        string SnapshotTime,
        RegistrationIdentity[] Candidates);

    private sealed record RegistrationIdentity(string Scheme, string Value);

    private sealed record RegistrationAliasGroup(string HandlingCaseId, RegistrationIdentity[] Aliases);

    private sealed record RegistrationField(string Field, string Status);

    private sealed record RegistrationResponse(
        string MessageId,
        string ContractVersion,
        string CanonicalRequestHash,
        ulong SourceRevision,
        string SnapshotTime,
        RegistrationAliasGroup[] AliasGroups,
        RegistrationField[] FieldStatuses,
        string Freshness,
        string ApplicationDecision);
}
