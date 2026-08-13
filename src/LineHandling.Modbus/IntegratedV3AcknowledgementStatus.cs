namespace CustomsPostalLogistics.LineHandling.Modbus;

public enum IntegratedV3AcknowledgementStatus
{
    None,
    Accepted,
    Completed,
    StaleEpoch,
    Conflict,
    Rejected,
    Fault,
}
