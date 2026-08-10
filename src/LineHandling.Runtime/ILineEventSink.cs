namespace CustomsPostalLogistics.LineHandling.Runtime;

public interface ILineEventSink
{
    Task RecordAsync(LineRuntimeEvent runtimeEvent, CancellationToken cancellationToken);
}
