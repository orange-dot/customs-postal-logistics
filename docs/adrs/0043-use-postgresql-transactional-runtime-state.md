# ADR 0043: Use PostgreSQL Transactional Runtime State

Status: Accepted (2026-08-11)

## Context

Integrated control must survive process failure between a durable decision and
a physical write, prevent two runtimes from actuating one line, preserve
append-only authority history, and deduplicate inbound and outbound work. A
file snapshot plus separate event and I/O writes cannot make those changes
atomic. Storage row versions alone do not establish equipment ownership.

## Decision

PostgreSQL is the only Slice 4 runtime store. Entity Framework Core with the
Npgsql provider maps mutable infrastructure entities to immutable domain
snapshots through explicit mappers. Domain unions never cross the persistence
boundary directly. A dedicated migrator applies reviewed migrations; the host
never calls `EnsureCreated` or `Migrate` and has no JSON or in-memory runtime
fallback. The deterministic virtual acceptance lane uses a test-only
transactional port that is not referenced or registered by the host.

The state-plus-history model stores the current line aggregate, current x-ray
correlations and operation ledger, registration snapshot history, append-only
customs statements and requirement-scoped manual resolutions, integration
inbox, pending physical and HTTP effects, and runtime event history.
`AggregateRevision` is a stable domain `bigint`. PostgreSQL `xmin` is an
additional optimistic storage-concurrency token, not a domain revision or
ownership mechanism.

An active line owner holds a dedicated, continuously open Npgsql connection
and a session advisory lock derived from `LineId`. After acquiring the lock it
atomically increments persistent `LineOwnerEpoch`, records its instance and
heartbeat, and includes the epoch in every physical command. Loss of the lease
connection cancels Modbus and serial dispatch, removes readiness, prevents new
effect claims, and enters reconciliation. A successor must acquire the lock
and a newer epoch; devices reject older epochs.

One transition transaction checks expected aggregate revision and owner epoch,
writes the new snapshot, appends domain/runtime events, and inserts pending
effects. Its closed expected outcomes are commit with the new revision,
revision conflict, and ownership loss. Unexpected database failures remain
exceptions at the infrastructure boundary.

Physical effects retain stable identity, owner epoch, command sequence, and a
canonical payload hash through `Pending`, `Claimed`, `Written`,
`DispatchUncertain`, `DeviceAcknowledged`, `PhysicallyObserved`, and
`Confirmed`. `Written` means bytes reached the transport only. Recovery reads
status or physical state before any identical safe retry; pulse commands are
never blindly repeated. `Delivered` is not a physical-command state.

Inbox identity includes source identity, contract version, and message ID.
HTTP request idempotency uses request ID plus canonical request hash: equal
input returns the earlier outcome, conflicting input is rejected, and a retry
after response loss retains the request ID. Authentication material is never
logged, and remote-authority and manual-operator principals remain distinct.

Package, tool, lock-file, and container-image versions are build provenance,
not architecture. They are pinned outside this ADR.

This decision selects the previously deferred Center Runtime datastore and
extends ADRs 0004, 0008, 0013, 0015, 0022, 0033, 0036, and 0040.

## Consequences

Failover and crash recovery become explicit and testable, at the cost of a
required database and a dedicated migration/lease lifecycle. Database
unavailability removes readiness instead of selecting a weaker store.

## Verification

Real PostgreSQL integration tests cover migration, revision and ownership
conflicts, exclusive advisory lease, epoch fencing, atomic transition writes,
inbox and HTTP idempotency, effect recovery, lease-loss cancellation, and the
absence of host migration or fallback paths.
