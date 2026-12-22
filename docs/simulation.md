# Simulation And Emulation Baseline

Status: Accepted design baseline (2026-08-15)

This document defines the simulation surface established and refined by
[ADR 0033](adrs/0033-make-simulation-and-emulation-first-class-capabilities.md),
[ADR 0034](adrs/0034-model-the-conveyor-behind-a-controller-emulator.md),
[ADR 0035](adrs/0035-emulate-equipment-and-authorities-through-public-contracts.md),
[ADR 0036](adrs/0036-use-deterministic-scenarios-and-evidence-bundles.md),
[ADR 0037](adrs/0037-use-layered-container-simulation-profiles.md),
[ADR 0038](adrs/0038-keep-core-and-center-control-in-the-system-under-test.md),
[ADR 0039](adrs/0039-use-modbus-tcp-raw-tcp-and-serial-equipment-boundaries.md),
[ADR 0040](adrs/0040-build-delivery-slices-simulator-first.md),
[ADR 0041](adrs/0041-use-go-for-non-production-simulators.md),
[ADR 0042](adrs/0042-coordinate-main-line-and-xray-ownership.md),
[ADR 0043](adrs/0043-use-postgresql-transactional-runtime-state.md),
[ADR 0044](adrs/0044-correlate-postal-controller-and-plant-handoff.md),
[ADR 0045](adrs/0045-deploy-local-sort-plans-through-the-migrator.md), and
[ADR 0046](adrs/0046-govern-configuration-as-versioned-operational-releases.md).
ADR 0038's partial supersession of ADRs 0034, 0035, and 0037 is recorded in the
[ADR index](adrs/index.md). This is an implementation contract. The bounded
Slice 1 conveyor plant, independent probe, Center Runtime integration, Podman
protocol lane, and evidence validator now exist. The bounded x-ray serial and
Matrix peers and product adapters also exist through their product-ready
milestone. Slice 4 owns the integrated x-ray/customs Gate A and retains the
standalone x-ray run as a prerequisite. Slice 5 implements the bounded Postal
Equipment v1 and integrated Modbus v3 path through physically confirmed local
sorting. Slice 6 adds the standalone independent-control peer for a bounded
`SQ-003` subset; no product component consumes it yet. The remaining emulator
catalogue, Kubernetes profile, and web console do not yet exist.

## Purpose

The simulation lab must let the real product code process synthetic physical,
authority, data, and network behaviour without access to a postal conveyor or
external systems. It supports deterministic verification, interactive
demonstration, adapter development, resilience exercises, and eventually
hardware-in-the-loop testing.

Simulation never supplies a production fallback and never creates production
authority or physical evidence.

The same deterministic lane also supports configuration change control. An
active and candidate operational release may be evaluated against identical
resolved inputs to produce a behavioural diff. Candidate and shadow outcomes
remain non-actuating and non-authoritative.

## Simulator-first delivery

An implementation slice defines its contracts and evidence boundary, builds
each required unavailable dependency as a standalone simulator, and closes a
simulator-ready conformance gate before implementing the real product
consumer. The slice then runs the real product against those accepted
simulators. Simulator-first sequencing never permits a simulator to implement
Center Runtime, Network Core, customs, routing, custody, or release logic.

The first executable plan is the
[Implementation Slice 1 backlog](backlog/implementation-slice-1.md). It builds
the deterministic Conveyor Plant Simulator, synthetic Modbus TCP server,
independent reference client, Docker packaging, and evidence path before the
Center Runtime Modbus client or line-control state machine.

Private production specifications and captures have also been reduced into a
public-safe [Simulator Capability Queue](backlog/simulator-capability-queue.md)
for x-ray serial, Matrix raw TCP, independent control, postal
registration/decision, and postal sorting exchange peers. The private sources
are evidence, not public fixtures or schemas.

## Component model

```mermaid
flowchart TB
    UI[Interactive Web Console]
    SC[Scenario Coordinator and Clock]
    CORE[Network Coordination Core under test]
    RT[Center Runtime under test]
    PLANT[Conveyor Plant Simulator / Modbus TCP server]
    XR[X-ray Equipment Emulator / virtual serial]
    MX[Matrix Peer Emulator / raw TCP]
    IC[Independent Control Simulator]
    PS[Postal Equipment Emulator]
    EXT[Registration, EDI and Customs Simulators]
    PEER[Inter-Center Exchange Peer Simulator]
    EV[Evidence Collector]

    UI --> SC
    SC --> CORE
    SC --> RT
    SC --> PLANT
    SC --> XR
    SC --> MX
    SC --> IC
    SC --> PS
    SC --> EXT
    SC --> PEER
    CORE <--> RT
    RT <-->|Modbus TCP| PLANT
    RT <--> XR
    RT <-->|plain TCP| MX
    RT <--> IC
    RT <--> PS
    RT <--> EXT
    RT <--> PEER
    SC --> EV
    CORE --> EV
    RT --> EV
    PLANT --> EV
    XR --> EV
    MX --> EV
    IC --> EV
    PS --> EV
    EXT --> EV
    PEER --> EV
```

The scenario coordinator controls time and inputs. It does not decide customs,
routing, or physical outcomes. The Center Runtime and, whenever Core behaviour
is in scope, the actual Network Core remain systems under test. Every external
emulator communicates through a real public port. A reviewed static package
fixture can initialize a Core-free centre scenario, but it provides no Core
behaviour or Core evidence.

## Simulation surface catalogue

| Surface | Normal behaviour | Fault and edge behaviour |
|---|---|---|
| Conveyor plant over Modbus TCP | Synthetic field I/O, item motion, feed/accumulation devices, zones, motor ramps, encoder feedback, sensor edges, trigger points, pushers, gates, chutes and station occupancy | Disconnect, rejected write, stale read, delayed state change, slip, overlap, tracking loss, blockage, jam, emergency stop, stuck/bouncing/missed sensor |
| X-ray serial boundary | Byte/frame-level ready/acquire and display/clear transitions, item correlation and opaque evidence reference over a selected RS-232 or RS-485 profile | Partial/corrupt/late frame, silence, disconnect/reopen, invalid framing or address, unavailable, device fault, missing image and mismatched correlation |
| Matrix raw-TCP boundary | Role declaration, length-framed decision and evidence-reference streams, correlation and connection lifecycle | Single-byte fragmentation, coalesced/split frames, wrong length, malformed or uncorrelated input, duplicate, delay, reconnect and timeout |
| Independent control | Separate control/data channel lifecycles, item snapshots, positive/restrictive statements, pre-DP2 intercept, manual requirement, cancellation/notification/statistics, and a separate sort proposal | Accept then restrict, post-DP2 retrieval, new restriction after resolution, one-channel loss, authentication/heartbeat/transfer failure, duplicate, delay, reorder and malformed input |
| Postal equipment | Scan/image observation, recognition, route-cell acceptance and confirmation | No-read, multiple candidates, timeout, wrong route, full chute, controller fault |
| Registration and EDI | Authenticated initial registration, enrichment, aliases, zero/one candidate and attributed decision exchange | Missing/partial document, multiple candidates, source conflict, duplicate retry, response loss, stale data, unavailable or invalid response |
| Postal sorting exchange | Versioned reference, item, plan, manifest, lot and result packages with separate upload, format-validation and semantic-validation outcomes | Warning, rejection, retry, duplicate, gap, conflict, out-of-order package, corrupt/partial archive, unknown reference and delayed error report |
| Customs/operator | Automatic, remote and manual statements, evidence-scoped resolution | Late or contradictory statement, delayed operator, invalid scope, attributed cancellation |
| Inter-centre peer | Manifest exchange, custody facts and retrieval delivery | Duplicate/gap/reorder, WAN partition, unsupported version, delayed delivery and custody disagreement |
| Real Network Core | Registry, capability, trust, schema, approved package publication and projections by actual Core nodes | Node loss, quorum loss, version skew, invalid or expired package and recovery; never an item command |

## Physical fidelity

The baseline plant uses a typed directed topology and one-dimensional
kinematics per segment. It models the position and timing needed to decide when
an item crosses a sensor, occupies a decision surface, misses a diverter, or
collides with blocked flow. It is not a three-dimensional mechanical design
tool.

The Center Runtime's Line Handling module is the single application owner of
line sequencing. Domain routing code sends it typed intentions; the line owner
uses its Modbus TCP client/master adapter to write actuator requests and read
field observations. The plant server/slave applies those requests to simulated
physics and exposes resulting sensor and equipment state. A protocol write,
observed coil or register change, physical action, and domain confirmation are
separate facts.

The plant also models equipment-side emergency-stop and protective-interlock
reactions. It does not reimplement Center Runtime sequencing, and the software
model does not claim to replace required hard-wired safety. A higher-fidelity
plant may later replace the baseline only through the same typed field-I/O and
Modbus TCP conformance tests.

## Transport fidelity

The Docker and Kubernetes protocol lanes use a synthetic Modbus TCP map for
the conveyor, length-framed application byte streams over plain TCP for the
Matrix and Postal Equipment peers, and virtual serial endpoints for x-ray
RS-232 or RS-485 profiles. X-ray
emulation is byte/frame accurate for the selected public synthetic profile,
including timing and stream faults, but stops at the equipment interface.

The in-process profile may bind typed ports directly for deterministic speed.
It proves domain and state-machine behaviour, not wire compatibility. Protocol
claims require the corresponding out-of-process lane. Exact production or
historical register maps, serial parameters, messages, schemas, and captures
remain in optional private profiles and never become baseline fixtures.

## Execution profiles

| Profile | Primary use | Shape |
|---|---|---|
| In-process | Fast deterministic scenarios, state machines, properties | Real Center Runtime domain and line-control modules, typed in-memory plant and external models, one virtual clock |
| Docker centre | Local end-to-end, wire adapters, UI, real process boundaries | Real Center Runtime, Modbus TCP plant, virtual-serial x-ray, raw-TCP Matrix peer and other emulators under Docker Compose |
| Kubernetes network | Multi-centre resilience, Core quorum, scale and version skew | Real Center Runtimes and a real quorate Network Core, network services, external emulators, and detailed or lightweight plant per centre |

Docker Compose is the canonical local integration platform. Kubernetes is the
canonical distributed simulation platform; it is not required for the fast
developer loop.

Center Runtime health endpoints remain unauthenticated for liveness and
readiness probing. Every `/simulation/*` control and state endpoint requires a
per-run bearer token supplied as `CPL_SIMULATION_CONTROL_TOKEN`. The runtime
binds to loopback by default and refuses a non-loopback listener unless
`CPL_ALLOW_NON_LOOPBACK_SIMULATION=true` is also set. Canonical runners create
a fresh token for each invocation, share it only with the Center Runtime and
scenario coordinator, and do not persist it in evidence or logs. This control
protects the simulation plane; it does not make a synthetic profile suitable
for production.

The Docker centre profile may initialize the runtime with a reviewed synthetic
package fixture when Core behaviour is outside the experiment boundary. A
Docker extension may instead run actual Core nodes. No profile substitutes a
Core emulator or a controller/PLC emulator, and no run may claim evidence for
a product component that it did not execute.

## Scenario contract

A scenario is bounded, versioned, synthetic data. It names the operational
configuration release or exact topology, policy, profile, plan, contract, and
model versions under comparison; initial items and custody; scheduled device
and authority events; injected faults; stop conditions; and expected
invariants. It contains no arbitrary scripts. Random generation always records
its seed and resolved values.

Virtual-time runs are the reproducible proof lane. Wall-clock runs are used for
interactive, protocol, load, and operational behaviour and are labelled as
such. External source timestamps may deliberately differ from simulation time
to exercise clock skew and ordering rules.

## Interactive console

The web console visualizes topology, moving items, motor/drive state, sensors,
diverters, stations, decisions, custody, and active faults. An operator can
pause, resume, step, change speed, and inject a typed item, statement, action,
or fault. Every interaction enters the scenario timeline and can be exported
for headless replay; the console has no direct database mutation path.

## Evidence contract

Each named run writes to `artifacts/simulation/<SimulationRunId>/` and includes
a manifest, resolved scenario, attributed timeline, invariant verdicts,
metrics, component logs or references, and a summary separating baseline,
latest result, and unknowns. Generated artifacts are not committed by default.

A configuration comparison additionally retains both release manifests and a
semantic behavioural diff covering changed requirements, routes, exceptions,
blocked cases, requested effects, and invariant results. A text-only diff is
not execution evidence.

An incomplete bundle is exploratory evidence, not a passed simulation proof.
Private real-world fixtures and protocol captures never enter a public bundle.

## Initial scenario suite

| Scenario | Required behaviour |
|---|---|
| `SIM-001 HappyImportReleaseAndSort` | Correlated registration, x-ray, release, DP2 confirmation, recognition, sort command, and physical route confirmation |
| `SIM-002 Dp2CollateralDiversion` | One restrictive occupant causes a set-valued diversion without changing a neighbour's legal disposition |
| `SIM-003 PreDp2IndependentIntercept` | Independent restriction wins before DP2 and is physically confirmed at the first safe point |
| `SIM-004 PostDp2LocalRetrieval` | A late restriction retrieves an item at the first controllable postal location in the same centre |
| `SIM-005 InterCenterRetrieval` | A restriction after dispatch follows in-transit custody and is executed by the next receiving centre |
| `SIM-006 ManualResolutionThenNewRestriction` | Manual resolution closes only referenced requirements; a later restriction opens a new episode |
| `SIM-007 XrayCorrelationFailure` | Missing, late, or mismatched evidence prevents automatic release |
| `SIM-008 SensorMotorAndJamFaults` | Modbus field-I/O, sensor, drive, jam, and emergency-stop faults preserve safety and truthful confirmation |
| `SIM-009 PostalNoReadAndWrongRoute` | Recognition and controller failures enter postal exception/reconciliation without inventing success |
| `SIM-010 EdiConflictAndOutage` | Conflict, staleness, and unavailability remain distinct and required data fails closed |
| `SIM-011 CorePartitionAndExpiredPlan` | Real Core nodes lose quorum; centres continue only valid or explicitly permitted last-known-good flows |
| `SIM-012 CustodyDiscrepancy` | Departure/receipt disagreement remains in transit and opens reconciliation |
| `SIM-013 ModbusReconnectAndStaleState` | Disconnect, restart, rejected writes, and stale reads cannot become actuator action or route confirmation |
| `SIM-014 XraySerialFramingFaults` | Both public RS-232 and RS-485 profiles preserve correlation and fail closed on partial, corrupt, late, or missing frames |
| `SIM-015 MatrixTcpStreamFaults` | Arbitrary TCP segmentation, coalescing, duplicate input, reconnect, and uncorrelated messages preserve deterministic processing |
| `SIM-016 IntegratedImportRelease` | DP1 batch resolution, plant/serial x-ray handoff, append-only Customs release, DP2 decision, and physical released-handoff confirmation remain separate recoverable facts |
| `SIM-017 IndependentControlBoundary` | Standalone intercept, retrieval, and cancellation statements over separate authenticated channels survive loss, duplication, delay, reorder, malformed input, identity reuse, and races; no receipt, heartbeat, transfer, or cancellation becomes release or physical execution |

## Current implementation status

The standalone Slice 1 conveyor plant, independent Modbus probe, evidence
validator, and protocol lane are implemented. Their canonical simulator gate
is:

```bash
python3 scripts/run_simulator_gate.py
```

That command closes only the simulator-ready Gate S. The real Center Runtime
integration and `SIM-013` acceptance are exercised separately with:

```bash
python3 scripts/run_slice.py --slice 1
```

The reviewed `slice1-gate-20260810T210633Z` execution contains two stable
virtual-time replays and one wall-clock Modbus TCP run under Podman Compose.
All six Slice 1 invariants pass. The evidence remains explicitly limited to
the synthetic conveyor profile; it does not establish production equipment,
customs, postal, Core, throughput, or hardware-safety claims.

The standalone `SQ-001` x-ray serial and `SQ-002` Matrix TCP peers, their
independent probes, public profile, and `SIM-014`/`SIM-015` protocol scenario
are also implemented. Their canonical simulator-ready gate is:

```bash
python3 scripts/run_xray_simulator_gate.py
```

The reviewed passing execution is
`xray-simulator-gate-20260811T184511Z`, with ignored protocol evidence under
`artifacts/simulation/xray-boundaries-20260811T184511Z/`.

The corresponding product-side contracts, pure correlation decisions, serial
adapter, Matrix adapter, and focused C# checks are product-ready. Their former
integrated Gate A is absorbed by Slice 4. Slice 4 adds the v2 integrated plant,
x-ray, Registration, and Customs peers, PostgreSQL/migrator profile, and the
canonical `python3 scripts/run_slice.py --slice 4` evidence path. Its three
physical terminal claims are limited to the import flow. No run claims
radiation, image formation, real equipment compatibility, Postal Sorting,
EDI, Independent Control, or hardware safety.

Slice 4 Gate A now accepts only repaired execution-backed evidence. Its
virtual lane executes the pure core through a transactional test port, its
Compose lane reads durable PostgreSQL truth, and its passing manifest must
match the current source-tree digest.

Slice 5 adds the standalone Postal Equipment v1 and integrated Modbus v3 gate,
the real Postal Sorting bounded context and adapters, local sort-plan
migration, and a PostgreSQL-backed Compose lane. Its canonical path is:

```bash
python3 scripts/run_slice.py --slice 5
```

The gate first produces a fresh passing Slice 4 prerequisite for the same
source tree, then a fresh passing Postal Gate S, eleven virtual postal
scenarios and ten crash cuts, and finally `SIM-001` with the real Center
Runtime and every protocol peer. Postal recognition, controller acceptance,
plant confirmation, and confirmed controller clear remain separate facts.
The evidence does not implement or claim `SQ-005` bulk exchange, EDI,
Independent Control, retrieval execution, dispatch, or inter-centre custody.
No current gate claims cross-artifact operational-release activation,
behavioural-diff reporting, or shadow evaluation.

The standalone Slice 6 independent-control peer and its independent probe
execute `SIM-017` with local processes only:

```bash
python3 scripts/run_independent_control_simulator_gate.py
```

That gate closes simulator readiness for the bounded `SQ-003` subset named in
the [Slice 6 backlog](backlog/implementation-slice-6-independent-control.md).
`SIM-003`, `SIM-004`, and `SIM-006` stay reserved for integrated runs in which
the real Center Runtime composes the statements and the plant confirms the
physical result. None of them has been executed.
