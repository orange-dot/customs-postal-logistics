using System.Collections.Immutable;
using CustomsPostalLogistics.Shared.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public enum RegistrationFieldStatus
{
    Present,
    Absent,
    Invalid,
    Conflicting,
    Corrected,
}

public sealed record RegistrationCandidate(
    TransitId TransitId,
    HandlingCaseId? HandlingCaseId,
    ImmutableArray<PostalItemIdentifier> Aliases,
    ImmutableDictionary<string, RegistrationFieldStatus> FieldStatuses,
    TransitRoute Decision);

public sealed record RegistrationBatchResult(
    long SourceRevision,
    DateTimeOffset SnapshotTime,
    DateTimeOffset FreshUntil,
    ImmutableArray<RegistrationCandidate> Candidates)
{
    public bool IsCoherentFor(long sourceRevision, DateTimeOffset at) =>
        SourceRevision == sourceRevision && SnapshotTime <= at && FreshUntil >= at;
}

public enum CustomsStatementSource
{
    Automatic,
    RemoteAuthority,
    ManualOperator,
}

public enum CustomsStatementKind
{
    Release,
    Inspection,
    Hold,
    Correction,
}

public sealed record CustomsStatement(
    string StatementId,
    HandlingCaseId HandlingCaseId,
    long SourceSequence,
    CustomsStatementSource Source,
    CustomsStatementKind Kind,
    string RequirementId,
    string EvidenceVersion,
    int Episode,
    string? SupersedesStatementId,
    DateTimeOffset OccurredAt);

public sealed record ManualResolution(
    string ResolutionId,
    HandlingCaseId HandlingCaseId,
    ImmutableHashSet<(string RequirementId, string EvidenceVersion)> Scope,
    DateTimeOffset OccurredAt);

public sealed record CustomsHistory(
    ImmutableArray<CustomsStatement> Statements,
    ImmutableArray<ManualResolution> Resolutions,
    long Cursor,
    long? MissingSourceSequence)
{
    public static CustomsHistory Empty { get; } = new([], [], 0, null);
}

public static class CustomsControl
{
    public static CustomsHistory Append(CustomsHistory history, CustomsStatement statement)
    {
        if (history.Statements.Any(existing => existing.StatementId == statement.StatementId))
        {
            return history;
        }

        var expected = history.Cursor + 1;
        if (statement.SourceSequence > expected)
        {
            return history with
            {
                Statements = history.Statements.Add(statement),
                MissingSourceSequence = expected,
            };
        }

        var statements = history.Statements.Add(statement);
        var cursor = AdvanceCursor(statements, history.Cursor);
        return history with
        {
            Statements = statements,
            Cursor = cursor,
            MissingSourceSequence = statements.Any(item => item.SourceSequence == cursor + 1)
                ? null
                : history.MissingSourceSequence == statement.SourceSequence ? null : history.MissingSourceSequence,
        };
    }

    public static CustomsHistory Resolve(CustomsHistory history, ManualResolution resolution) =>
        history.Resolutions.Any(existing => existing.ResolutionId == resolution.ResolutionId)
            ? history
            : history with { Resolutions = history.Resolutions.Add(resolution) };

    public static CustomsDisposition Evaluate(CustomsHistory history, HandlingCaseId handlingCaseId)
    {
        if (history.MissingSourceSequence is not null)
        {
            return CustomsDisposition.HoldRequired;
        }

        var statements = history.Statements
            .Where(statement => statement.HandlingCaseId == handlingCaseId)
            .OrderBy(statement => statement.SourceSequence)
            .ToArray();
        if (statements.Length == 0)
        {
            return CustomsDisposition.Unknown;
        }

        var latestEpisode = statements.Max(statement => statement.Episode);
        var active = statements.Where(statement => statement.Episode == latestEpisode).ToArray();
        if (active.Any(statement => statement.Kind == CustomsStatementKind.Hold && !IsResolved(history, statement)))
        {
            return CustomsDisposition.HoldRequired;
        }
        if (active.Any(statement => statement.Kind == CustomsStatementKind.Inspection && !IsResolved(history, statement)))
        {
            return CustomsDisposition.InspectionRequired;
        }

        return active.Any(statement => statement.Kind == CustomsStatementKind.Release)
            ? CustomsDisposition.ReleaseReady
            : CustomsDisposition.Unknown;
    }

    private static bool IsResolved(CustomsHistory history, CustomsStatement statement) =>
        history.Resolutions.Any(resolution =>
            resolution.HandlingCaseId == statement.HandlingCaseId &&
            resolution.Scope.Contains((statement.RequirementId, statement.EvidenceVersion)));

    private static long AdvanceCursor(ImmutableArray<CustomsStatement> statements, long cursor)
    {
        var known = statements.Select(statement => statement.SourceSequence).ToHashSet();
        while (known.Contains(cursor + 1))
        {
            cursor++;
        }
        return cursor;
    }
}
