using System.Collections.Immutable;
using System.Net.Http.Json;
using System.Text.Json;
using CustomsPostalLogistics.LineHandling.Runtime;
using CustomsPostalLogistics.Shared.Contracts;

namespace CenterRuntime.Host;

public sealed class CustomsClientOptions
{
    private readonly string _credential;

    public CustomsClientOptions(string principal, string credential)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(principal);
        ArgumentException.ThrowIfNullOrWhiteSpace(credential);
        Principal = principal;
        _credential = credential;
    }

    public string Principal { get; }

    internal void Apply(HttpRequestMessage request)
    {
        request.Headers.Add("X-Simulation-Principal", Principal);
        request.Headers.Add("X-Simulation-Credential", _credential);
    }
}

public union CustomsPollOutcome(
    CustomsPollCompleted,
    CustomsPollGap,
    CustomsPollUnavailable,
    CustomsPollInvalid);

public sealed record CustomsPollCompleted(long Cursor, ImmutableArray<CustomsStatement> Statements, string MessageId);

public sealed record CustomsPollGap(long Cursor, long Expected, long Observed, ImmutableArray<CustomsStatement> Prefix);

public sealed record CustomsPollUnavailable;

public sealed record CustomsPollInvalid(string Code);

public sealed class CustomsClient(HttpClient client, CustomsClientOptions options)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public async Task<CustomsPollOutcome> PollAsync(long cursor, CancellationToken cancellationToken)
    {
        if (cursor < 0)
        {
            return new CustomsPollInvalid("negative-cursor");
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, $"/v1/customs/statements?cursor={cursor}");
        options.Apply(request);
        try
        {
            using var response = await client.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return new CustomsPollUnavailable();
            }
            var body = await response.Content.ReadFromJsonAsync<PollResponse>(JsonOptions, cancellationToken)
                .ConfigureAwait(false);
            if (body is null || body.ContractVersion != "synthetic-customs-v1")
            {
                return new CustomsPollInvalid("invalid-customs-contract");
            }
            var statements = body.Statements.Select(Map).ToImmutableArray();
            return body.Gap is { } gap
                ? new CustomsPollGap(checked((long)body.Cursor), checked((long)gap.Expected), checked((long)gap.Observed), statements)
                : new CustomsPollCompleted(checked((long)body.Cursor), statements, body.MessageId);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or TaskCanceledException)
        {
            return new CustomsPollUnavailable();
        }
        catch (Exception error) when (error is JsonException or ArgumentException or InvalidOperationException or OverflowException)
        {
            return new CustomsPollInvalid("invalid-customs-payload");
        }
    }

    private static CustomsStatement Map(Statement statement) => new(
        statement.StatementId,
        new HandlingCaseId(Guid.Parse(statement.HandlingCaseId)),
        checked((long)statement.SourceSequence),
        statement.Source switch
        {
            "automatic" => CustomsStatementSource.Automatic,
            "remote_authority" => CustomsStatementSource.RemoteAuthority,
            "manual_operator" => CustomsStatementSource.ManualOperator,
            _ => throw new InvalidOperationException("Unsupported customs statement source."),
        },
        statement.Kind switch
        {
            "release_authorised" => CustomsStatementKind.Release,
            "manual_inspection" => CustomsStatementKind.Inspection,
            "control_required" or "rejected" => CustomsStatementKind.Hold,
            _ => throw new InvalidOperationException("Unsupported customs statement kind."),
        },
        statement.RequirementId ?? string.Empty,
        statement.EvidenceVersion ?? string.Empty,
        checked((int)statement.Episode),
        statement.Supersedes,
        DateTimeOffset.Parse(statement.ActionTime));

    private sealed record PollResponse(
        string MessageId,
        string ContractVersion,
        ulong Cursor,
        Statement[] Statements,
        Gap? Gap);

    private sealed record Gap(ulong Expected, ulong Observed);

    private sealed record Statement(
        string StatementId,
        string HandlingCaseId,
        string Source,
        ulong SourceSequence,
        string Kind,
        string? RequirementId,
        string? EvidenceVersion,
        string? Supersedes,
        ulong Episode,
        string ActionTime);
}
