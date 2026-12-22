# Simulator Capability Queue

Status: Partially realised capability queue (2026-08-12)

This queue preserves public-safe behavioural requirements derived from private
production specifications, captures, and legacy implementations. It does not
copy their names, endpoints, identities, payloads, mappings, packet values,
schemas, or timing constants. Exact compatibility belongs in optional private
adapter packs governed by ADR 0035.

The queue is governed by
[ADR 0040](../adrs/0040-build-delivery-slices-simulator-first.md). None of
these product consumers may be implemented before its required simulator-ready
gate. The
[Implementation Slice 1 backlog](implementation-slice-1.md) builds only the
Conveyor Plant Simulator; the capabilities below remain outside that slice.

`SQ-001` and `SQ-002` are implemented through their standalone simulator and
product gates and their integration is exercised by Slice 4. Slice 4 Gate A
is closed only by its repaired execution-backed evidence: scenario
expectations are post-execution oracles, Compose truth is read from
PostgreSQL, and `partial` or legacy declarative bundles are rejected.

Only the registration batch/read subset of `SQ-004` is implemented by Slice
4; the broader decision-peer fault and lifecycle matrix remains queued.
Postal Equipment v1 is the Slice 5 real-time boundary for recognition and
prepare/clear operations. It is deliberately distinct from the bulk-exchange
surface below. The whole `SQ-005` capability remains queued.

A bounded `SQ-003` subset is simulator ready through the
[Slice 6 backlog](implementation-slice-6-independent-control.md): pre-DP2
intercept, post-DP2 retrieval, and cancellation over separate control and data
channels. That backlog lists every deferred `SQ-003` behaviour. No product
consumer exists yet.

## Capability map

| Queue ID | Public simulator | Future product consumer | Public contract boundary |
|---|---|---|---|
| `SQ-001` | X-ray Serial Equipment Simulator | X-ray station adapter and correlation module | Virtual RS-232 or RS-485 byte/frame channel |
| `SQ-002` | Matrix Peer Simulator | Matrix raw-TCP adapter and x-ray evidence/decision mapping | Plain TCP application stream, separate from serial and Modbus |
| `SQ-003` | Independent Control Peer Simulator | Independent Control Integration and its separate postal proposal mapper | Stateful control and data channels with a private-compatible codec seam |
| `SQ-004` | Postal Registration/Decision Peer Simulator | Registration intake and attributed customs-decision adapters | Authenticated request/response service with versioned synthetic documents |
| `SQ-005` | Postal Sorting Exchange Simulator | Postal Sorting data exchange and bulk-plan/result adapters | Versioned bulk upload/download packages and validation reports |

## `SQ-001` — X-ray serial equipment

### Required public behaviour

- Represent point-to-point and addressed serial profiles without assuming that
  one production device supports both.
- Emit item-display/acquisition and item-clear/completion transitions with an
  explicit correlation identity.
- Separate station presence, acquisition state, evidence readiness, and
  decision state; one cannot manufacture another.
- Exercise partial reads, arbitrary frame boundaries, silence, corrupt frame,
  wrong identity, late clear, duplicate transition, disconnect/reopen, device
  busy, and device fault.
- Keep image bytes optional and opaque; public fixtures use synthetic evidence
  references only.

### Simulator-ready gate

An independent serial probe drives normal display/clear and every closed fault
over virtual endpoints for both public electrical profiles. Evidence proves
byte/frame handling and correlation but makes no claim about radiation,
imaging, or a real vendor protocol.

## `SQ-002` — Matrix raw-TCP peer

### Required public behaviour

- Model connection establishment followed by an explicit synthetic client
  role/subscription declaration.
- Keep decision events and evidence-reference events as separate message
  families even if one physical peer publishes both.
- Use a public length-framed synthetic envelope with message kind, source time,
  correlation identity, and bounded body.
- Stream every attributed decision transition; an earlier positive event is
  not erased when a later restrictive event arrives.
- Deliver a frame in one write, many fragments down to single-byte fragments,
  several coalesced frames, or a split length prefix.
- Exercise wrong length, unsupported kind, invalid text/body, early close,
  stalled frame, duplicate, delay, reorder, reconnect, multiple subscribers,
  and uncorrelated decision/evidence input.

### Simulator-ready gate

An independent TCP client reassembles arbitrary segmentation and rejects
malformed or unbounded frames. Separate subscription roles receive only their
declared synthetic message families. Public tests contain no real packet bytes,
paths, identifiers, endpoints, or vendor XML.

## `SQ-003` — independent control peer

This peer has two logical roles that must not collapse into one decision:
independent control authority and a positive postal sort proposal. A single
external session may carry facts for both, but the Center Runtime maps them to
separate attributed source statements before composition.

### Required public behaviour

- Model independent control and data channel lifecycles, including
  authentication, heartbeat, transfer start/stop, reconnect, and channel-local
  failure.
- Exchange correlated item-data snapshots with optional synthetic evidence and
  address fields; absence and partial content remain explicit.
- Issue an intercept/segregate requirement, cancellation statement, response,
  execution notification, and reconciliation/statistics observation as
  separate events.
- Issue a postal destination proposal through a distinct mapping path.
- Exercise positive-then-restrictive, duplicate, delayed, reordered,
  unauthenticated, malformed, unknown-message, message-identity reuse,
  heartbeat loss, one-channel-only loss, rejected transfer start, command
  cancellation race, pre-DP2 intercept, post-DP2 retrieval, and manual
  inspection resolution followed by a new restriction.
- Never let a cancellation, acknowledgement, heartbeat, successful transfer,
  or positive sort proposal imply customs release or physical execution.

### Simulator-ready gate

A public synthetic codec and state machine pass the complete lifecycle and
fault suite without a Center Runtime. An optional private codec pack may prove
compatibility with the historical ASN.1 message family, but neither that schema
nor encoded frames enter the public tree or baseline evidence.

## `SQ-004` — postal registration/decision peer

### Required public behaviour

- Model authenticated request/response operations for a versioned registration
  snapshot and an attributed customs-decision statement.
- Preserve absent, empty, invalid, stale, conflicting, and corrected fields as
  different outcomes rather than normalizing them into one missing value.
- Separate transport acceptance, document validation, application acceptance,
  and the later business statement.
- Exercise authentication failure, request timeout, response loss after
  acceptance, duplicate retry, partial document, invalid type, unknown field,
  unsupported version, contradictory update, out-of-order response, and
  uncorrelated decision.
- Use fictional people, addresses, identifiers, operators, stations, bags, and
  values in every public fixture.

### Simulator-ready gate

An independent client proves authentication, registration, decision, missing
data, retry/idempotency, timeout, and contradiction scenarios. The public
contract uses neutral versioned documents and does not reproduce a production
service name, operation name, namespace, schema, credential shape, or payload.

## `SQ-005` — postal sorting bulk exchange

### Required public behaviour

- Exchange versioned synthetic packages for address/reference data, item
  information, sort plans, statistics, manifests, lot contents, lot results,
  and validation/error reports.
- Keep package identity, creation time, producer, consumer, schema version,
  content kind, and checksum explicit.
- Distinguish upload transport outcome, format validation, semantic/master-data
  validation, accepted-with-warning, rejection, and downstream processing.
- Process explicitly ordered packages deterministically while retaining
  duplicate, gap, conflict, and supersession history.
- Exercise retry after ambiguous upload, duplicate package identity, partial or
  corrupt archive, missing member, unsupported version, invalid record,
  unknown reference, conflicting plan version, out-of-order arrival, delayed
  validation report, and large-object reference failure.
- Store synthetic large objects outside the message body and exchange opaque
  evidence references; public scenarios do not contain real images or bulk
  operational data.

### Simulator-ready gate

An independent exchange driver uploads and receives each synthetic package
family, proves idempotent retries and separate validation phases, and produces
complete evidence for success, warning, failure, gap, duplicate, and recovery.
Exact historical file names, schemas, consumer identities, service paths, and
data dictionaries remain private.

## Sequencing rule

Queue order does not by itself select future delivery-slice order. Before a
future slice starts, its backlog chooses the smallest subset of these
capabilities needed for one vertical outcome, defines their contract-ready and
simulator-ready gates, and names the first integrated scenario. Building a
universal peer simulator before a consuming slice is prohibited by ADR 0040.
