using System.Collections.Immutable;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public sealed record LineTransition(LineState State, ImmutableArray<LineEffect> Effects);
