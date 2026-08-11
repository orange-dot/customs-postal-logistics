using CustomsPostalLogistics.Xray.Contracts;

namespace CustomsPostalLogistics.Xray.Runtime;

public interface IXrayEquipmentPort
{
    Task<WriteXrayCommandOutcome> WriteAsync(
        XrayEquipmentCommand command,
        CancellationToken cancellationToken);

    Task<ReadXrayMessageOutcome> ReadAsync(CancellationToken cancellationToken);
}
