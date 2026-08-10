using CustomsPostalLogistics.LineHandling.Contracts;

namespace CustomsPostalLogistics.LineHandling.Runtime;

public interface IConveyorFieldIo
{
    Task<ReadFieldStateOutcome> ReadStateAsync(
        CorrelationId correlationId,
        CancellationToken cancellationToken);

    Task<FieldWriteOutcome> WriteAsync(
        FieldCommand command,
        CancellationToken cancellationToken);
}
