namespace CustomsPostalLogistics.Xray.Runtime;

public sealed record XrayInputRejected(XrayCorrelationState State, string Code);
