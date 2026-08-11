using CustomsPostalLogistics.Xray.Contracts;

namespace CustomsPostalLogistics.Xray.Runtime;

public interface IMatrixMessagePort
{
    Task<ReadMatrixMessageOutcome> ReadAsync(CancellationToken cancellationToken);
}
