# Implementation Slice 4 — Integrated Import Line

Status: Complete — Gates C, S, R1–R5, and repaired execution-backed Gate A closed (2026-08-12)

This slice implements [ADR 0042](../adrs/0042-coordinate-main-line-and-xray-ownership.md)
and [ADR 0043](../adrs/0043-use-postgresql-transactional-runtime-state.md)
under the simulator-first order of [ADR 0040](../adrs/0040-build-delivery-slices-simulator-first.md).

## Experiment boundary

The system under test is the real Center Runtime coordinating DP1,
Registration, x-ray, Customs, and DP2 for one integrated import line. Its
unavailable dependencies are independent Go plant, x-ray, Matrix,
Registration, and Customs peers. PostgreSQL is a real runtime dependency, not
an emulator.

The slice can claim fenced single-owner dispatch, atomic durable transitions,
recovery without blind resend, separate physical and controller truth,
append-only customs history, set-valued DP2 control, and the three import-flow
physical terminal confirmations. It cannot claim Postal Sorting, EDI,
Independent Control, production protocol compatibility, x-ray mechanics,
radiation/imaging behaviour, hardware safety certification, or production
throughput.

The Slice 2 Gates C, S, and R remain historical completed delivery gates. The
standalone `SIM-014` and `SIM-015` x-ray run is a mandatory prerequisite. Gate
A below absorbs the former standalone Slice 2 integration obligation and
records both prerequisite scenario IDs and their run identifier in its
manifest.

## Gate C — contracts

The checked-in contract set is:

- `synthetic-integrated-line-v2.json`: one Modbus session, owner epoch and
  sequence command block, acknowledgement/readback split, coherent snapshot
  headers, bounded DP1 candidates with overflow, handoff sensors, DP2
  occupancy, and three confirmations;
- `synthetic-xray-v2.json`: capacity one, operation identity/hash, device
  epoch, explicit operation/status vocabulary, and no v1 downgrade;
- `synthetic-registration-v1.json`: one coherent batch lookup per DP1
  snapshot, alias grouping, field status, freshness, and source revision;
- `synthetic-customs-v1.json`: append-only automatic/remote/manual statements,
  stable cursor and source sequence, gaps, corrections, and scoped resolution;
- the ownership, transition/effect, recovery, and failure vocabularies in
  ADRs 0042 and 0043; and
- `slice4-scenario-v1.schema.json`, the three base scenarios, and three
  separately named crash variants.

Expected Gate A artifacts are `run-manifest.json`,
`resolved-scenario.json`, `timeline.ndjson`, `invariants.json`, `metrics.json`,
`summary.md`, component logs, and a gate manifest with build/profile/digest
provenance and Slice 2 prerequisite run IDs. Generated runs remain under
`artifacts/simulation/<SimulationRunId>/` and are ignored.

## Gate S — independent Go peers

The standard-library-first peers keep v1 regression lanes unchanged and add:

- integrated plant v2 command acknowledgement, readback, coherent snapshots,
  overflow, fencing, handoff/DP2 occupancy, and release/inspection/hold
  confirmation;
- x-ray v2 TCP byte bridge, capacity-one operation ledger, status handshake,
  device epoch, restart, conflict, unknown-after-restart, and response loss;
- scenario-driven Matrix messages with stable message IDs;
- Registration batch lookup with coherent revision/freshness and request
  idempotency; and
- Customs polling and distinct remote/manual principals with cursor gap,
  correction, scoped resolution, and request idempotency.

Independent probes cover normal, duplicate, conflicting, gap, restart, and
response-loss cases. `go test`, race, vet, production isolation, contract
drift, and public-safety scans are part of the gate.

## Gate R1 — durability

`Shared.Contracts` contains only `HandlingCaseId`, `TransitId`, and validated
`PostalItemIdentifier`. `CenterRuntime.Postgres` supplies the EF state/history
model, immutable mappers, atomic transition store, advisory lease and fencing,
inbox/outbox, and effect recovery. `CenterRuntime.DatabaseMigrator` is the only
runtime migration entry point. Real PostgreSQL integration checks prove the
storage and lease semantics.

## Gate R2 — Line Handling and DP1

The immutable multi-transit line aggregate owns operational mode, transit and
surface occupancy, equipment health, the last coherent field snapshot,
command/acknowledgement/confirmation ledger, aggregate revision, and owner
epoch. The Modbus v2 adapter rejects torn snapshots and overflow. DP1 performs
one Registration batch lookup and retains `Outward`, `Rework`, and
`ManualHandling` as legitimate terminals alongside import continuation.

## Gate R3 — x-ray

The serial v2 adapter performs operation/status recovery. The durable x-ray
process state distinguishes plant observations, serial controller operations,
and Matrix evidence. Handoff/handback mismatches enter reconciliation and the
Slice 4 host rejects serial v1.

## Gate R4 — Customs and DP2

Customs history retains automatic, remote, and manual statements with stable
source ordering, gaps, corrections, and requirement/evidence-scoped
resolution. Resolution is not release and a later restriction opens a new
episode. The line owner derives the occupant set; any unknown or restrictive
occupant selects the restrictive surface command. Collateral diversion does
not alter the releasable neighbour's legal disposition.

## Gate R5 — host

`CenterRuntimeWorker` supervises bounded line-mailbox, Modbus, serial, Matrix,
Registration, Customs, and outbox-recovery loops. Only the mailbox mutates the
aggregate. Health reports liveness, database/migration readiness, lease,
equipment, and business readiness separately. Lease loss cancels both physical
dispatch loops immediately. The integrated host has no JSON or in-memory
fallback and never migrates its database.

## Gate A — acceptance

The canonical command is:

```bash
python3 scripts/run_slice.py --slice 4
```

`--slice 1` remains the unchanged Slice 1 gate. Slice 4 first records fresh
standalone `SIM-014`/`SIM-015` prerequisite evidence, then runs deterministic
virtual variants and a Compose profile with PostgreSQL, the migrator, real
Center Runtime, and all protocol peers.

Gate A is closed only by its repaired evidence path. The virtual lane executes
the pure core through a test-only transactional port, while the Compose lane
reads its final projection from PostgreSQL state and history. Scenario
`expectedProjection` values are post-execution oracles and no expected
invariant is copied into a passing verdict. A prerequisite manifest must be
`pass`; `partial` and older declarative bundles are rejected. Manifests record
Git commit, dirty state, stable source-tree digest, prerequisite digest, and
profile, schema, image, and toolchain provenance.

The required base scenarios are:

- `SIM-016`: normal DP1 → x-ray → Customs → DP2 release. Its fixed restart
  point is after committing a pending `ClearXray` effect and before dispatch;
- `SIM-002`: release-ready and restrictive/manual occupants share DP2, the
  surface diverts, `CustomsInspectionConfirmed` is physical, and the legal
  release remains while the neighbour is `DivertedAsCollateral`; and
- `SIM-007`: x-ray mismatch, source gap, or device restart produces
  `CustomsHoldConfirmed` and never release.

Separate `SIM-016` crash variants cover commit-before-dispatch,
send-before-acknowledgement persistence, and serial-return-before-downstream
plant observation. Recovery uses operation status or physical readback and
never blind resend.

Cross-profile comparison projects only final handling-case/transit outcome,
active requirements, customs history head, x-ray correlation status, DP2
surface decision, and physical release/inspection/hold confirmations. Full
timelines and transport timing need not match.

## Required invariants

- only one Center Runtime holds the line lease and the old epoch is fenced;
- lease loss immediately cancels Modbus and serial dispatch;
- revision and ownership conflicts cannot partially persist a transition;
- torn snapshot, DP1 overflow, unknown occupant, source gap, x-ray mismatch,
  conflict, or changed device epoch fail closed;
- duplicates and reorder converge without earlier release;
- manual resolution alone cannot release and later restriction opens a new
  episode;
- written or acknowledged commands never substitute for independent physical
  observation;
- release-ready collateral keeps its legal disposition; and
- database loss never selects JSON or in-memory runtime state.

## Remaining unknowns

Private register/serial/HTTP contracts, production credentials and policy,
hardware safety, x-ray mechanics and imaging, throughput, long-duration
operations, Postal Sorting, EDI, Independent Control, and production migration
operations remain outside this slice.
