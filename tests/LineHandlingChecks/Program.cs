using LineHandlingChecks;

await StateMachineChecks.RunAsync();
await SnapshotChecks.RunAsync();
await ModbusAdapterChecks.RunAsync();
Console.WriteLine("Line Handling checks passed: state, failure, persistence, cancellation, backpressure, and Modbus contracts are fail-closed.");
