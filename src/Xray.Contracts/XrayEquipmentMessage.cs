namespace CustomsPostalLogistics.Xray.Contracts;

public union XrayEquipmentMessage(
    XrayStationReady,
    XrayAcquisitionAccepted,
    XrayItemDisplayed,
    XrayEvidenceAvailable,
    XrayItemCleared,
    XrayDeviceBusy,
    XrayDeviceFaulted);
