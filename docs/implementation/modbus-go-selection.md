# Slice 1 Modbus Selection

Status: Selected (2026-08-10)

## Boundary

Slice 1 needs a Modbus TCP server for the synthetic plant, an independent
client for the standalone conformance probe, and a product-side Center Runtime
client behind the typed field-I/O port.

## Result

- The server uses the Go standard library (`net`, `io`, and
  `encoding/binary`) behind a small field-I/O consumer interface. Slice 1 needs
  six function codes and explicit malformed-frame, disconnect, and shutdown
  control; a general protocol framework would not reduce the measured code or
  lifecycle surface.
- The independent probe uses `github.com/grid-x/modbus`, pinned in `go.mod`.
  It supplies a separately implemented client codec, context-aware operations,
  connection reuse, timeout configuration, and a BSD-3-Clause license.
- `github.com/things-go/go-modbus` is rejected because its upstream repository
  is archived and explicitly unmaintained.
- The Center Runtime client uses .NET `TcpClient`, `NetworkStream`, and bounded
  binary parsing behind `IConveyorFieldIo`. It keeps Modbus addresses out of
  domain types and maps timeout, disconnect, protocol exception, malformed
  response, and caller cancellation to distinct typed outcomes. This small
  six-function-code surface did not justify another product dependency.

The plant server supports function codes 0x01, 0x02, 0x03, 0x04, 0x05, and
0x06 only. Unsupported functions, addresses, quantities, and values return
bounded Modbus exceptions. The server and probe share only the checked-in
synthetic profile and scenario data; they do not share a wire codec.

## Re-evaluation triggers

Re-evaluate this selection before expanding beyond the selected function
codes, adding production equipment compatibility, or accepting a dependency
whose server lifecycle and malformed-input behaviour have not been measured by
the same conformance fixtures.
