using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public interface ILineHandlingPort
{
    SubmitMovementOutcome Submit(MovementIntent intent);
}
