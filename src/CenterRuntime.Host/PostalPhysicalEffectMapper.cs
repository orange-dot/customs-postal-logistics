using CustomsPostalLogistics.LineHandling.Contracts;
using CustomsPostalLogistics.PostalSorting.Runtime;

namespace CenterRuntime.Host;

internal static class PostalPhysicalEffectMapper
{
    public static LinePostalEffect ToLineEffect(PostalPhysicalEffect effect) => new(
        effect.EffectId,
        effect.PayloadHash,
        effect.OwnerEpoch,
        effect.CommandSequence,
        new LinePostalDestination(effect.ExpectedPort.Value, effect.IsExceptionRoute),
        effect.Status == PostalPhysicalEffectStatus.Claimed);
}
