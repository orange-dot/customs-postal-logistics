using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace Slice4Evidence;

internal sealed record TestInboxAccepted;

internal sealed record TestInboxReplay;

internal sealed record TestInboxConflict;

internal union TestInboxPutOutcome(TestInboxAccepted, TestInboxReplay, TestInboxConflict);

internal sealed class TestTransactionalPort(LineAggregate initial)
{
    private readonly Dictionary<string, string> _inbox = new(StringComparer.Ordinal);
    private readonly Dictionary<Guid, PhysicalEffect> _effects = [];
    private readonly List<Slice4ObservedEvent> _timeline = [];
    private LineAggregate _state = initial;
    private long _timelineSequence;

    public LineAggregate State => _state;

    public IReadOnlyDictionary<Guid, PhysicalEffect> Effects => _effects;

    public IReadOnlyList<Slice4ObservedEvent> Timeline => _timeline;

    public int DurableCommitCount { get; private set; }

    public int InboxReplayCount { get; private set; }

    public bool ApplyInput(
        Slice4InputEvent input,
        string? transitId,
        Action action)
    {
        var hash = CanonicalHash(input);
        var put = PutInbox(input.MessageId, hash);
        var accepted = put switch
        {
            TestInboxAccepted => true,
            TestInboxReplay => false,
            TestInboxConflict => throw new InvalidOperationException(
                $"Scenario input {input.MessageId} was replayed with another canonical hash."),
            null => throw new InvalidOperationException("Invalid test inbox outcome."),
        };
        if (!accepted)
        {
            InboxReplayCount++;
            AppendObserved(
                input.AtMs,
                "test-transactional-port",
                "input_replayed",
                input.MessageId,
                transitId,
                new { canonicalHash = hash });
            return false;
        }

        AppendObserved(
            input.AtMs,
            "scenario-coordinator",
            input.Kind,
            input.MessageId,
            transitId,
            new { input.Value, input.SourceSequence, canonicalHash = hash });
        action();
        return true;
    }

    public void Commit(
        IntegratedLineTransition transition,
        int simulationTimeMs,
        string causalMessageId)
    {
        var revision = checked(_state.AggregateRevision + 1);
        _state = transition.Snapshot with
        {
            AggregateRevision = revision,
            LineOwnerEpoch = _state.LineOwnerEpoch,
        };
        foreach (var effect in transition.PendingEffects)
        {
            if (!_effects.TryAdd(effect.EffectId, effect))
            {
                throw new InvalidOperationException($"Effect {effect.EffectId:D} was committed twice.");
            }
        }
        foreach (var domainEvent in transition.Events)
        {
            AppendObserved(
                simulationTimeMs,
                "center-runtime",
                domainEvent.Kind,
                causalMessageId,
                null,
                new { domainEvent.Payload, occurredAt = domainEvent.OccurredAt });
        }
        DurableCommitCount++;
    }

    public LineAggregate Rehydrate() => _state;

    public PhysicalEffect? Claim(Guid effectId, long ownerEpoch)
    {
        if (!_effects.TryGetValue(effectId, out var effect) ||
            effect.OwnerEpoch != ownerEpoch ||
            effect.Status != PhysicalEffectStatus.Pending ||
            _state.LineOwnerEpoch != ownerEpoch)
        {
            return null;
        }
        var claimed = effect with { Status = PhysicalEffectStatus.Claimed };
        _effects[effectId] = claimed;
        return claimed;
    }

    public void RecordEffectStatus(Guid effectId, PhysicalEffectStatus status)
    {
        if (!_effects.TryGetValue(effectId, out var effect))
        {
            throw new InvalidOperationException($"Unknown test effect {effectId:D}.");
        }
        _effects[effectId] = effect with { Status = status };
    }

    public long? SequenceOf(string kind) => _timeline
        .Where(item => item.Kind == kind)
        .Select(item => (long?)item.Sequence)
        .FirstOrDefault();

    private TestInboxPutOutcome PutInbox(string messageId, string hash)
    {
        if (_inbox.TryGetValue(messageId, out var existing))
        {
            return existing == hash ? new TestInboxReplay() : new TestInboxConflict();
        }
        _inbox.Add(messageId, hash);
        return new TestInboxAccepted();
    }

    private void AppendObserved(
        int simulationTimeMs,
        string component,
        string kind,
        string messageId,
        string? transitId,
        object payload) => _timeline.Add(new Slice4ObservedEvent(
            ++_timelineSequence,
            simulationTimeMs,
            component,
            kind,
            messageId,
            transitId,
            _state.AggregateRevision,
            payload));

    private static string CanonicalHash(Slice4InputEvent input)
    {
        var bytes = JsonSerializer.SerializeToUtf8Bytes(input, Slice4Json.Options);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}

internal static class Slice4Json
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
    };
}
