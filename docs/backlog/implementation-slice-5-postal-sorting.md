# Implementation Slice 5 — Physically Confirmed Postal Sorting

Status: Complete — Gates 0, C, S, R1–R4, and A are closed by execution-backed evidence (2026-08-12)

This slice implements [ADR 0044](../adrs/0044-correlate-postal-controller-and-plant-handoff.md)
and [ADR 0045](../adrs/0045-deploy-local-sort-plans-through-the-migrator.md)
under the simulator-first order of [ADR 0040](../adrs/0040-build-delivery-slices-simulator-first.md).

## Experiment boundary

The system under test is the real Center Runtime from
`ReleasedHandoffConfirmed` through postal recognition, a pinned local sort
plan, Postal Equipment prepare/clear, an atomically authorised integrated
Modbus v3 effect, and correlated planned or exception physical readback. The
Go Postal Equipment and integrated plant are independent peers. PostgreSQL and
the database migrator are real runtime dependencies.

The slice claims one import-flow postal route or exception physically
confirmed at the expected port, controller capacity held until clear, and a
new retrieval-required episode for a restriction linearized after effect
claim. It does not claim `SQ-005` bulk exchange, EDI, Independent Control,
retrieval execution, dispatch, inter-centre custody, production equipment
compatibility, throughput, or hardware safety.

## Gate 0 — prerequisite truth

The unchanged `python3 scripts/run_slice.py --slice 4` command now executes the
real pure core through a test-only transactional port in its virtual lane and
reads the Compose projection from PostgreSQL. `expectedProjection` is only a
post-execution oracle, and invariant verdicts are calculated from executed
timelines and durable state. `slice4_evidence.py` only packages and validates
those observations. A Slice 4 prerequisite is accepted only when its gate
manifest is `pass`, every bundle is `execution-backed-v2`, and its
`sourceTreeDigest` equals the Slice 5 source tree.

Every Gate 4 and Gate 5 manifest records Git commit, dirty state, the stable
tracked/non-ignored-untracked source-tree digest, prerequisite manifest
digests, and profile, schema, image, and toolchain digests. Dirty trees may be
tested, but they are never hidden.

## Gate C — contracts

`PostalSorting.Contracts`, `PostalSorting.Runtime`, and `PostalSorting.Tcp`
own postal identities and named DTOs. `Shared.Contracts` remains limited to
`HandlingCaseId`, `TransitId`, and `PostalItemIdentifier`. Recognition,
exception reason, route progress, and physical outcome are independent state
dimensions. Operation-specific native unions remain internal and every
consumer names each case plus `null`; wire and persistence boundaries use
explicit DTO mappers.

The checked-in contract set includes:

- `synthetic-postal-equipment-v1.json`, a 64 KiB length-framed TCP stream;
- `synthetic-integrated-postal-line-v3.json`, which preserves the v2 snapshot
  prefix and adds typed postal command, acknowledgement, occupancy, port,
  confirmation, and fault fields;
- strict Postal TCP v1 and sort-plan schemas;
- a C#/Go sort-plan golden vector and local deployment fixture; and
- `slice5-acceptance-v1.json`, eleven postal scenarios and ten crash points.

## Gate S — standalone peers

The canonical standalone gate is:

```bash
python3 scripts/run_postal_simulator_gate.py
```

`postald`, `postal-probe`, and `line-v3-probe` prove prepare/clear,
idempotent retry and conflict, capacity one, response-loss status recovery,
replay/gap/reorder, fragmentation/coalescing, restart and stale owner,
planned readback, wrong route, full chute, occupancy mismatch, plant fault,
production isolation, and v1/v2 regression. The Go implementation is
standard-library-first and serializes each connection's writes with one
`sync.Mutex`.

## Gate R1 — pure postal domain

The immutable postal case pins plan provenance and retains append-only
recognition and control history. Pure decisions receive clock, IDs, plan, and
observations as values. Recognition/controller facts never mutate physical
truth. A late restriction preserves earlier physical history and appends a
new retrieval episode.

## Gate R2 — PostgreSQL and upgrade

Postal cases, recognition/history, controller operations, plan/status ledger,
causal inbox/outbox, control episodes, and physical-effect provenance are
durable. Real PostgreSQL checks cover fresh migration; an upgrade from the
actual Slice 4 migration; v2 pending-effect quarantine; plan constraints;
append-only triggers; causal conflicts; and concurrent admission and claim.
Confirmed v2 effects remain history, while nonterminal v2 effects become
`ReconciliationRequired` with explicit v2 profile provenance.

## Gate R3 — adapters

The Postal TCP adapter uses bounded reads, strict UTF-8 JSON, explicit DTO
mappers, source-sequence recovery, and targeted operation status. The separate
Modbus v3 adapter does not make v2 interpret v3. Postal operations and Modbus
effects have distinct ledgers. Uncertain dispatch uses status/readback before
retry, and lease loss cancels Postal TCP, x-ray serial, and Modbus work.

## Gate R4 — mailboxes and clear lifecycle

`PostalSortingCoordinator` owns the postal mailbox and TCP session. The line
mailbox remains the sole line writer and physical-effect claim authority. Its
atomic authorization transaction establishes the restriction race order.
The controller slot stays occupied from accepted preparation through
confirmed `ClearPostalRoute`; restart or unknown clear requires
reconciliation. Health reports connection, plan, slot, and postal business
readiness separately.

## Gate A — acceptance

The canonical command is:

```bash
python3 scripts/run_slice.py --slice 5
```

It runs, in order, a fresh passing Slice 4 prerequisite for the same source
tree, a fresh passing Postal Gate S, the virtual acceptance matrix, and a
Compose lane with real PostgreSQL, migrator/plan import, Center Runtime, and
all protocol peers. The final Compose projection is read from durable postal
and line aggregates, history, plan and controller ledgers, and physical
effects. The comparison is deliberately narrow: postal case and route
identity/revision, recognition head, exception, pinned plan, logical and
physical destination, controller prepare/clear, physical outcome, and
retrieval-required episode.

The virtual matrix covers `SIM-001`, `SIM-009` no-read, ambiguity, timeout,
identity-mismatch, controller rejection, full chute, wrong route,
accepted-but-unconfirmed, both `SIM-011` restriction/claim orders, and capacity one.
Ten named recovery cuts span transition commit, TCP dispatch and status,
prepare, effect commit and atomic claim, Modbus dispatch and acknowledgement,
plant readback, clear, restart, and lease loss. Generated evidence remains
under `artifacts/simulation/<SimulationRunId>/` and is ignored.

Required final checks include locked restore/build, EF pending-model check,
real PostgreSQL fresh/upgrade tests, architecture checks, Go format/test/race/
vet, Slopwatch with no new findings, contract drift, public safety, production
isolation, and database-fallback rejection.
