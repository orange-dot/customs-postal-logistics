namespace CustomsPostalLogistics.Xray.Contracts;

public union WriteXrayCommandOutcome(
    XrayCommandWritten,
    XrayCommandWriteTimedOut,
    XrayCommandDisconnected,
    XrayCommandInvalid);
