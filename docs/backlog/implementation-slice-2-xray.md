# Implementation Slice 2 — X-ray Boundaries

Status: Gates C, S, and R implemented; Gate A absorbed by Slice 4 Gate A (2026-08-11)

This bounded slice follows [ADR 0040](../adrs/0040-build-delivery-slices-simulator-first.md).
It selects only `SQ-001` and `SQ-002` from the
[Simulator Capability Queue](simulator-capability-queue.md): the serial x-ray
equipment boundary and the separate Matrix raw-TCP boundary. Later authority,
registration, and postal peers remain queued.

## Experiment boundary

The standalone gate proves the public synthetic RS-232 and addressed RS-485
frame profiles, x-ray acquisition/display/evidence/clear separation, typed
equipment faults, Matrix length framing, arbitrary stream segmentation,
subscription-role isolation, bounded input, and production-mode rejection.

The product-ready gate proves the C# semantic contracts, pure correlation
decisions, serial adapter, and Matrix TCP adapter. An equipment clear,
evidence reference, decision message, socket write, or successful parse never
becomes customs authority or physical release.

This slice does not claim radiation, imaging, real vendor compatibility,
customs authority, physical release, or a complete Center Runtime scenario.
Hardware claims still require hardware/private packs. The integration
obligations are absorbed by Slice 4 Gate A and do not rewrite this slice's
completed C/S/R history.

## Contract-ready Gate C

Gate C fixes:

- `contracts/simulation/synthetic-xray-v1.json` as the versioned public-safe
  serial and Matrix profile;
- `scenarios/xray/SIM-014-015-xray-boundaries.json` as the bounded standalone
  protocol scenario;
- `Xray.Contracts` as the typed correlation, equipment-message, command,
  Matrix-message, and operation-specific failure vocabulary; and
- explicit wall-clock protocol evidence with a named run identity and
  excluded claims.

The serial synthetic frame has a fixed magic/version header, an explicit
profile address, a bounded JSON body, and CRC-32 integrity. Matrix uses a
four-byte big-endian length followed by a bounded versioned JSON envelope.
These public profiles are new synthetic contracts, not copies of a historical
or vendor protocol.

## Simulator-ready Gate S

The Go module implements:

- `xrayd`, a stdin/stdout virtual serial peer for point-to-point RS-232 and
  addressed RS-485 profiles;
- `xray-probe`, an independent process driver for the normal lifecycle and
  every closed serial fault;
- `matrixd`, a plain TCP peer with explicit decision/evidence subscriptions;
- `matrix-probe`, an independent bounded stream client for both roles; and
- package conformance tests for partial reads, corruption, silence, late and
  duplicate transitions, busy/fault/disconnect, whole/single-byte/coalesced
  frames, split prefixes, malformed or unbounded input, early close, stall,
  delay, reorder, multiple subscribers, and uncorrelated messages.

The canonical standalone command is:

```bash
python3 scripts/run_xray_simulator_gate.py
```

It writes a gate summary under `artifacts/xray-simulator-gate/` and a complete
wall-clock protocol evidence bundle under
`artifacts/simulation/<SimulationRunId>/`. The simulator gate runs without a
Center Runtime consumer.

The reviewed passing execution is
`xray-simulator-gate-20260811T184511Z`; its ignored evidence run is
`xray-boundaries-20260811T184511Z`.

## Product-ready Gate R

The pinned .NET 11 Preview 6 product projects are:

- `Xray.Contracts`, which exposes no wire DTOs or simulator types;
- `Xray.Runtime`, whose `XrayCorrelationControl` is deterministic and retains
  every Matrix decision transition rather than replacing earlier facts;
- `Xray.Serial`, which owns synthetic frame parsing, CRC/address validation,
  partial I/O, cancellation, timeouts, and disconnect outcomes; and
- `Xray.MatrixTcp`, which owns TCP lifetime, bounded length framing,
  subscription declaration, body mapping, cancellation, and reconnect-ready
  disposal.

`tests/XrayChecks` exercises the pure core and both real product adapters with
independently encoded fixtures and loopback TCP. Architecture checks enforce
inward references, one public contract type per file, pure-core forbidden API
rules, and the product-to-simulator prohibition.

## Gate A — absorbed by Slice 4 Gate A

The standalone Slice 2 Gate A is no longer scheduled independently. Slice 4
Gate A owns the real Center Runtime orchestration, durable correlation,
configuration, resource lifetime, and attributed evidence obligations. Its
manifest must include fresh `SIM-014` and `SIM-015` standalone prerequisite run
IDs before it may claim integrated acceptance. Until Slice 4 Gate A passes,
this document continues to claim only the product-ready libraries and
standalone peers described above.

## Remaining unknowns

- serial-device configuration and real electrical behaviour;
- real Matrix contract variants, authentication, and reconnect policy;
- durable correlation-store technology and retention;
- opaque image-store integrity and access controls;
- throughput, backpressure, long-running recovery, and hardware-in-the-loop;
- private compatibility packs; and
- any customs, release, or physical-route outcome beyond this boundary.
