using XrayChecks;

CorrelationChecks.Run();
await SerialAdapterChecks.RunAsync();
await MatrixAdapterChecks.RunAsync();
Console.WriteLine("X-ray checks passed: serial framing, Matrix streams, and correlation decisions remain explicit and fail-closed.");
