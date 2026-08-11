namespace CustomsPostalLogistics.Xray.Contracts;

public union ReadXrayMessageOutcome(
    XrayMessageRead,
    XrayMessageReadTimedOut,
    XrayMessageDisconnected,
    XrayMessageInvalidFrame);
