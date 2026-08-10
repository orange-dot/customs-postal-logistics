# Implementation Slice 1 Backlog: Simulator-First Conveyor Control

Status: Complete — Gates C, S, R, and A closed (2026-08-10)

This is the first executable delivery slice for the successor repository. It
is governed by
[ADR 0040](../adrs/0040-build-delivery-slices-simulator-first.md) and does not
change the broader import-first business roadmap.

## Current execution status

- Gate C (`S1-001`–`S1-006`): **complete**.
- Gate S (`S1-101`–`S1-108`): **pass**. The latest reviewed local run is
  `simulator-gate-20260810T210329Z`, with six stable virtual-time executions
  and three validated Podman Compose Modbus protocol executions.
- Gate R (`S1-201`–`S1-206`): **complete**. The real Center Runtime host,
  typed Modbus TCP adapter, single-writer line state machine, persistence,
  reconciliation, and contract/architecture checks are implemented.
- Gate A (`S1-301`–`S1-307`): **pass**. The reviewed run is
  `slice1-gate-20260810T210633Z`, containing two stable virtual-time
  executions and one Podman Compose Modbus protocol execution. All six
  `SIM-013` invariants pass and both lanes agree on the sole physical
  confirmation for `transit-final`.

The simulator gate is reproducible with
`python3 scripts/run_simulator_gate.py`; the complete slice is reproducible
with `python3 scripts/run_slice.py --slice 1`. Run bundles remain under the
ignored `artifacts/simulation/` tree; gate-level logs and summaries remain
under the ignored `artifacts/simulator-gate/` and `artifacts/slice1-gate/`
trees. None is source-controlled.

## Outcome

Run the real Center Runtime Line Handling module against a standalone Conveyor
Plant Simulator over the public synthetic Modbus TCP profile. Demonstrate
normal motion, sensor-derived tracking, a commanded diverter, connection loss,
stale field state, restart reconciliation, and truthful physical confirmation.

The simulator must be executable and accepted before implementation begins on
the Center Runtime Modbus consumer or line-control behaviour.

## Experiment boundary

**System under test:** the real Center Runtime host, its single line-state
owner, control state machine, and Modbus TCP client adapter.

**Simulated dependency:** the physical conveyor and its field I/O, represented
by a deterministic Conveyor Plant Simulator and a Modbus TCP server adapter.

**Independent simulator probe:** a small reference Modbus client used only to
prove the simulator before the Center Runtime consumer exists. It contains no
Center Runtime sequencing or domain decisions.

**Scenario input:** a non-production composition adapter submits a
prevalidated synthetic movement intent through the same typed Line Handling
application port that later product modules will use. It cannot mutate runtime
state directly, and production startup rejects the adapter. This slice proves
physical line control, not the authority required to create that intent in a
real customs flow.

**Claimed when accepted:** the public synthetic field-I/O semantics, line
sequencing, connection-state handling, requested-versus-observed state,
physical-event correlation, and evidence pipeline work together in the
in-process and Docker centre profiles.

**Not claimed:** compatibility with any real register map or device; real
electrical, drive, or conveyor timing; customs release; DP1/DP2 legality; x-ray
or Matrix integration; postal sorting; Core behaviour; hardware safety
certification; production throughput; or Kubernetes resilience.

The source-grounded independent-control, Matrix, x-ray serial, postal
registration/decision, and postal sorting exchange requirements are retained
in the [Simulator Capability Queue](simulator-capability-queue.md). They are
deliberately not dependencies of this physical-control slice.

## Minimal synthetic plant

The checked-in plant profile is intentionally fictional and contains only what
this slice needs:

- an induction zone, transfer zone, and decision zone;
- entry, tracking, and exit presence sensors;
- modeled motor/drive state and movement feedback;
- one two-position diverter with normal and exception exits;
- one equipment-side emergency stop and a communication watchdog;
- synthetic items with bounded length, position, and velocity; and
- faults for jam, stuck sensor, delayed actuation, rejected write, stale read,
  connection loss, and plant restart.

No address, timing, scaling, topology dimension, or identity is copied from a
real installation. The synthetic profile uses a fail-safe stop when its command
watchdog expires. A later production equipment profile must make its own
reviewed communication-loss behaviour explicit.

## Delivery order and gates

```mermaid
flowchart LR
    C[Contract ready]
    S[Plant simulator implemented]
    G[Simulator-ready gate]
    R[Center Runtime implemented]
    I[Integrated scenario evidence]

    C --> S --> G --> R --> I
```

`G` is a hard backlog dependency. Repository scaffolding and contract work may
exist before it; Center Runtime behaviour or its Modbus client may not.

### Gate C — Contract ready

- Typed field-I/O semantics distinguish command request, protocol result,
  observed field value, physical event, and domain confirmation.
- Observation quality represents at least fresh, stale, unknown, and invalid
  state without using absence as success.
- A versioned synthetic topology and Modbus mapping are public and contain no
  production values.
- Scenario inputs, bounded faults, invariants, and evidence events are defined
  before simulator implementation.

### Gate S — Simulator ready

- The plant runs deterministically from an injected clock and stable event
  ordering.
- An independent reference client can drive normal movement and every selected
  Modbus failure without a Center Runtime process.
- `PLANT-001 NormalTransit`, `PLANT-002 JamAndEmergencyStop`, and
  `PLANT-003 DisconnectRestartAndStaleState` pass the standalone conformance
  suite.
- The Docker image exposes only synthetic endpoints, reports readiness, shuts
  down cleanly, and writes attributed simulator events.
- Public-safety and production-isolation checks pass.

### Gate R — Product ready

- The real Center Runtime uses the same typed contract and has no reference to
  simulator projects or simulator-control schemas.
- One logical line owner performs sequencing and reconciliation.
- A Modbus write acknowledgement never becomes actuator or route confirmation.
- Unknown, stale, contradictory, disconnected, or restart state prevents a
  positive physical confirmation until reconciliation succeeds.
- The production profile rejects the synthetic map and simulator endpoint.

### Gate A — Slice accepted

- `SIM-013 ModbusReconnectAndStaleState` passes in virtual-time in-process mode
  and in the Docker centre protocol lane.
- Both runs produce complete, separate evidence bundles and state their clock
  modes. Cross-profile comparison agrees on domain decisions and invariants,
  while transport timing is not required to be byte-for-byte identical.
- The slice summary separates intended baseline, latest runs, and remaining
  unknowns. No evidence claim extends beyond this document's experiment
  boundary.

## Backlog

All `S1-001` through `S1-307` items in this backlog are complete. The tables
retain their dependency and acceptance definitions as the review record.

### Contract and proof foundation

| ID | Deliverable | Depends on | Acceptance evidence |
|---|---|---|---|
| `S1-001` | Scaffold bounded Line Handling contracts, plant simulator, hosts, tests, and architecture-test projects | — | Solution builds with dependency rules; product projects cannot reference simulator projects; one public contract type per file |
| `S1-002` | Define the typed conveyor field-I/O semantic contract | `S1-001` | Contract represents commands, observations, quality, sequencing, timestamps, connection state, and explicit outcomes without Modbus addresses |
| `S1-003` | Define synthetic plant topology and Modbus profile v1 | `S1-002` | Versioned fixture validates; every point maps to a typed semantic signal; public-safety review confirms that all values are fictional |
| `S1-004` | Define Slice 1 scenario and invariant vocabulary | `S1-002`, `S1-003` | Data-only schemas reject scripts, unknown event/fault kinds, missing bounds, and undeclared versions |
| `S1-005` | Define evidence events and bundle validation for the slice | `S1-002`, `S1-004` | Validator requires manifest, resolved scenario, attributed timeline, invariant verdicts, metrics, logs/references, and baseline/latest/unknown summary |
| `S1-006` | Evaluate and select the Modbus TCP library behind an adapter seam | `S1-002`, `S1-003` | Measured spike covers client/server support, cancellation, reconnect, malformed input, licensing, maintenance, and deterministic testability; selection is recorded without leaking it into domain types |

Completing `S1-001` through `S1-006` closes Gate C.

### Conveyor Plant Simulator — implemented first

| ID | Deliverable | Depends on | Acceptance evidence |
|---|---|---|---|
| `S1-101` | Implement injected simulation clock and deterministic event queue | Gate C | Repeated runs with equal inputs produce the same normalized event order; wall-clock access is rejected in the plant core |
| `S1-102` | Implement item, zone, motor/drive, sensor, diverter, exit, jam, and safety-state models | `S1-101` | Unit/property tests cover movement, sensor edges, actuation windows, occupancy, collision risk, jam, and emergency stop |
| `S1-103` | Implement semantic field-I/O state and command watchdog | `S1-102` | Tests separate requested and actual state; watchdog expiry enters the synthetic safe stop; stale/unknown quality is explicit |
| `S1-104` | Implement bounded simulator-control input for items, time, and typed faults | `S1-101`, `S1-102`, `S1-004` | Control input cannot mutate plant storage directly, invent device types, or run arbitrary code; every action enters the timeline |
| `S1-105` | Implement the Modbus TCP server/slave adapter over the synthetic profile | `S1-003`, `S1-006`, `S1-103` | Wire tests cover reads, writes, rejected writes, disconnect, reconnect, stale state, delayed changes, and restart without exposing private maps |
| `S1-106` | Implement the independent Modbus reference client and conformance suite | `S1-004`, `S1-005`, `S1-105` | The client drives `PLANT-001` through `PLANT-003`; it has no product sequencing logic and produces complete simulator evidence |
| `S1-107` | Package the plant, reference client, scenario coordinator, and evidence collector for Docker | `S1-104`, `S1-106` | Compose starts from a clean checkout, readiness is truthful, shutdown is bounded, generated artifacts are ignored, and no production configuration is accepted |
| `S1-108` | Execute and review the simulator-ready gate | `S1-101`–`S1-107` | Standalone conformance runs pass, evidence bundles validate, replay is stable where virtual time is used, protocol evidence is labelled, and public-safety scan is clean |

`S1-108` closes Gate S. No `S1-2xx` item can become Ready before it.

### Real Center Runtime — starts after the simulator gate

| ID | Deliverable | Depends on | Acceptance evidence |
|---|---|---|---|
| `S1-201` | Implement the minimal real Center Runtime host and validated synthetic CenterProfile | Gate S | Host starts without Core, loads only reviewed code-defined capabilities, rejects the synthetic profile in production mode, and reports readiness truthfully |
| `S1-202` | Implement the Center Runtime Modbus TCP client/master adapter | `S1-201`, `S1-006` | Adapter conformance tests use the already accepted plant server and expose typed outcomes for timeout, disconnect, rejected write, malformed response, and restart |
| `S1-203` | Implement the single-writer line-control state machine | `S1-201`, `S1-202` | It converts a prevalidated movement intent into bounded sequencing without customs or postal policy and keeps command, observation, action, and confirmation distinct |
| `S1-204` | Implement field-state freshness, watchdog, reconnect, and restart reconciliation | `S1-202`, `S1-203` | Unknown/stale/disconnected state blocks confirmation; restart reads and reconciles physical state rather than replaying assumed success |
| `S1-205` | Emit attributed Center Runtime events for evidence collection | `S1-005`, `S1-203`, `S1-204` | Timeline links movement intent, Modbus operation, observation, predicted state, physical event, and confirmation by run and correlation identifiers |
| `S1-206` | Add architecture, state-machine, and adapter contract tests | `S1-202`–`S1-205` | Tests prove one line writer, inward dependencies, no simulator reference, cancellation/backpressure, and fail-closed handling of every closed adapter outcome |

Completing `S1-201` through `S1-206` closes Gate R.

### Integration and acceptance

| ID | Deliverable | Depends on | Acceptance evidence |
|---|---|---|---|
| `S1-301` | Compose the real Center Runtime with the accepted plant simulator and evidence services | Gate R, `S1-107` | All process and protocol boundaries are explicit; health does not imply business readiness; no PLC or Core emulator exists |
| `S1-302` | Implement virtual-time `SIM-013` through the in-process field-I/O model | `S1-204`, `S1-205` | Normalized replay is stable and every named invariant has pass/fail/not-evaluated evidence references |
| `S1-303` | Implement Docker-centre `SIM-013` over real Modbus TCP | `S1-301`, `S1-302` | The run is labelled protocol/wall-clock evidence and demonstrates disconnect, stale state, restart, reconciliation, and no false confirmation |
| `S1-304` | Compare in-process and Docker outcomes | `S1-302`, `S1-303` | Domain decisions and safety invariants agree; allowed transport-timing differences are documented rather than normalized away |
| `S1-305` | Add the canonical Slice 1 acceptance command | `S1-304` | `python3 scripts/run_slice.py --slice 1` runs both lanes, validates both bundles, prints their run identifiers, and exits non-zero on missing or failed evidence |
| `S1-306` | Prove simulation/production isolation and public safety | `S1-301`, `S1-305` | Production startup rejects simulator endpoints, control APIs, and synthetic maps; sanitizer finds no private identifiers, endpoints, mappings, frames, or raw evidence |
| `S1-307` | Close the slice documentation and evidence review | `S1-305`, `S1-306` | README and architecture name the executable smoke path; evidence summary separates baseline/latest/unknowns; no unexecuted scenario is described as passing |

`S1-301` through `S1-307` close Gate A and the implementation slice.

## Canonical command

`S1-305` provides this repository-root acceptance path:

```bash
python3 scripts/run_slice.py --slice 1
```

It runs the same checked-in `SIM-013` scenario through the virtual-time
in-process lane and the Docker-centre-labelled Modbus protocol lane, executed
with Podman Compose. Each execution has
its own `SimulationRunId` and complete directory under
`artifacts/simulation/<SimulationRunId>/`; the command must not merge their
timelines or clock claims.

## Expected artifacts

Before either lane starts, its run directory and expected files are known. A
complete bundle contains:

- `run-manifest.json`;
- `resolved-scenario.json`;
- `timeline.ndjson`;
- `invariants.json`;
- `metrics.json`;
- component log files or durable references; and
- `summary.md` with intended baseline, latest result, and remaining unknowns.

The reviewed `slice1-gate-20260810T210633Z` summary references both virtual
bundles and the protocol bundle. Each validates independently; Slice 1
acceptance is **closed**.

## Remaining unknowns after Slice 1

Even a successful slice intentionally leaves these questions open for later
measured work:

- real equipment mapping, electrical behaviour, watchdog configuration, and
  safety validation;
- production line dimensions, speeds, timing distributions, and capacity;
- multi-item overlap, set-valued DP2 diversion, and full predictive tracking;
- x-ray serial, Matrix raw-TCP, independent-control, customs, EDI, postal, and
  inter-centre protocol behaviour;
- durable Center Runtime persistence and recovery beyond the line-control
  snapshot needed by this slice; and
- Core deployment, quorum, packages, projections, and multi-centre operation.
