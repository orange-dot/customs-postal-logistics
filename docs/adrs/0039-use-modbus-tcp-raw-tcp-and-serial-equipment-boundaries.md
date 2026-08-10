# ADR 0039: Use Modbus TCP, Raw TCP, And Serial Equipment Boundaries

Status: Accepted (2026-08-10)

## Context

The centre integrates with several kinds of equipment, but they do not share
one transport. Treating every device as a generic high-level service would
miss field timing, stream framing, serial behaviour, reconnects, and partial
I/O. Copying historical register maps or wire messages into a public
repository would expose private implementation material and would make the new
product depend on accidental legacy details.

## Decision

Use distinct, versioned adapter boundaries for the following transport
families:

1. **Conveyor field I/O uses Modbus TCP.** The Center Runtime adapter is the
   client/master and the conveyor equipment or Conveyor Plant Simulator is the
   server/slave. A typed field-I/O contract separates domain signal names from
   coils, registers, scaling, polarity, and device layout. The public simulator
   uses a deliberately synthetic Modbus mapping. Production and historical
   mappings are deployment-owned private adapter profiles and must pass the
   same semantic conformance suite.
2. **Matrix integration uses a plain application TCP byte stream.** It is not
   Modbus. Its adapter owns connection lifecycle, application framing,
   correlation, bounded buffering, timeout, reconnect, duplicate/late input,
   and stream fragmentation or coalescing. A successful socket write or parse
   is not a physical or business confirmation.
3. **X-ray equipment uses RS-232 or RS-485 serial boundaries.** A device profile
   explicitly selects the electrical mode and versioned application framing.
   RS-485 profiles also declare any addressing and half-duplex behaviour they
   require. The public X-ray emulator operates at byte/frame level through a
   virtual serial endpoint and models timing, partial frames, corruption,
   silence, disconnect/reopen, invalid framing, late response, and device
   fault. It models the interface, not radiation, image formation, or image
   interpretation.

Docker and Kubernetes profiles must preserve these boundaries. They may use
operating-system pseudo-terminals or a transport-only serial bridge to provide
virtual serial endpoints, but the bridge cannot translate a serial contract
into business outcomes. The concrete virtual-device mechanism remains an
implementation selection and must be named in run provenance.

Transport adapters convert bytes and field values into typed, attributed
observations. They never infer release, interception, sorting success, custody,
or physical confirmation from transport success or silence. Loss, ambiguity,
invalid input, stale state, or an uncorrelated response remains explicit and
follows the accepted fail-closed domain rules.

The public repository contains synthetic maps, frames, identities, scenarios,
and conformance fixtures only. It must not contain real endpoints, equipment
identifiers, serial settings, register maps, raw historical messages,
proprietary schemas, or captures. Optional private profiles can provide exact
equipment compatibility without changing the public domain ports.

## Consequences

The simulation lab can exercise the same transport classes as a real centre
while the public product remains independent of restricted mappings and
messages. Adapter and emulator work is more detailed than service-level mocks,
and each device profile needs explicit lifecycle, framing, and failure tests.

## Verification

The conveyor conformance suite compares the in-process field-I/O model and the
Modbus TCP emulator for the same typed observations and commands, including
disconnect, stale reads, rejected writes, delayed state changes, and restart.
Matrix tests cover arbitrary stream segmentation, coalescing, reconnect,
duplicate, malformed, late, and uncorrelated input. X-ray tests run the same
synthetic frames over virtual RS-232 and RS-485 profiles and cover timing,
partial/corrupt frames, silence, addressing where configured, and reconnect.

Public-safety validation scans tracked documentation, fixtures, examples, and
history-bound content for private endpoints, identifiers, mappings, and raw
protocol evidence. Production startup rejects synthetic simulator profiles and
virtual-device endpoints.
