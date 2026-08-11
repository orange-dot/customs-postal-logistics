namespace CustomsPostalLogistics.LineHandling.Runtime;

public union LineRuntimeStatus(
    LineRuntimeStarting,
    LineRuntimeOperational,
    LineRuntimeFaulted);
