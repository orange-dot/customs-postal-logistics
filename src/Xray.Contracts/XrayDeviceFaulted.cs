namespace CustomsPostalLogistics.Xray.Contracts;

public sealed record XrayDeviceFaulted(string Code, DateTimeOffset ObservedAt);
