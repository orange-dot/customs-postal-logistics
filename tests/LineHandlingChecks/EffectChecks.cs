using System.Collections.Immutable;
using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.LineHandling.Runtime;

namespace LineHandlingChecks;

internal static class EffectChecks
{
    public static IReadOnlyList<FieldCommand> Commands(ImmutableArray<LineEffect> effects)
    {
        var commands = new List<FieldCommand>();
        foreach (var effect in effects)
        {
            if (effect is FieldCommandRequested(var command))
            {
                commands.Add(command);
            }
        }

        return commands;
    }

    public static IReadOnlyList<LineRuntimeEvent> Events(ImmutableArray<LineEffect> effects)
    {
        var events = new List<LineRuntimeEvent>();
        foreach (var effect in effects)
        {
            if (effect is RuntimeEventRaised(var runtimeEvent))
            {
                events.Add(runtimeEvent);
            }
        }

        return events;
    }

    public static IReadOnlyList<PhysicalConfirmation> Confirmations(ImmutableArray<LineEffect> effects)
    {
        var confirmations = new List<PhysicalConfirmation>();
        foreach (var effect in effects)
        {
            if (effect is ConfirmationRaised(var confirmation))
            {
                confirmations.Add(confirmation);
            }
        }

        return confirmations;
    }
}
