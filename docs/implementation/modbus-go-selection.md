# Slice 1 Go Modbus Selection

Status: Selected (2026-08-10)

## Boundary

Slice 1 needs a Modbus TCP server for the synthetic plant and an independent
client for the standalone conformance probe. The product-side client remains a
later S1-2xx decision and is not selected here.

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

The plant server supports function codes 0x01, 0x02, 0x03, 0x04, 0x05, and
0x06 only. Unsupported functions, addresses, quantities, and values return
bounded Modbus exceptions. The server and probe share only the checked-in
synthetic profile and scenario data; they do not share a wire codec.

## Re-evaluation triggers

Re-evaluate this selection before expanding beyond the selected function
codes, adding production equipment compatibility, or accepting a dependency
whose server lifecycle and malformed-input behaviour have not been measured by
the same conformance fixtures.
