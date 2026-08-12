# ADR 0042: Coordinate Main Line And X-Ray Ownership

Status: Accepted (2026-08-11)

## Context

The import line has one main conveyor controller and a separate x-ray conveyor
black box. A serial acknowledgement can prove that the x-ray controller
accepted an operation, but it cannot prove that a physical item crossed either
handoff boundary. Treating protocol completion as position truth permits early
DP2 release; treating both controllers as concurrent line owners permits
contradictory actuation.

## Decision

One active Center Runtime owns one Modbus TCP session to the integrated
line/DP1/DP2 controller and one serial session to the x-ray controller. The
line mailbox is the only writer of the multi-transit line aggregate. A durable
process manager coordinates DP1, Registration, x-ray, Customs, and DP2 without
owning their attributed facts.

X-ray coordination is the closed state set `MainLineOwned`,
`HandoffToXrayPending`, `XrayOperationActive`, `HandbackPending`,
`MainLineReturned`, and `HandoffReconciliationRequired`. Entering
`XrayOperationActive` requires both a coherent upstream plant observation that
the expected transit left the main line and a compatible serial handoff
acceptance. Serial return-ready or completion never returns physical ownership.
Only the correlated downstream plant observation enters `MainLineReturned`.
Any mismatch enters reconciliation and blocks DP2 release.

The serial v2 profile uses a stable operation identifier, canonical payload
hash, and device epoch for explicit handoff, acquisition, clear, return, and
status operations. Equal operation identity and payload are idempotent;
different payload is a conflict. A device restart changes its epoch and an
unknown earlier operation is never reported as success. Recovery performs a
status handshake before any safe identical retry. The accepted serial v1
profile remains a regression fixture and is rejected by the Slice 4 runtime;
there is no automatic downgrade.

Every line command carries the active owner epoch and command sequence. The
integrated Modbus v2 profile separates acknowledgement from physical readback,
uses matching snapshot headers around one bounded register block, reports DP1
candidate overflow explicitly, and reports DP2 occupancy without transit
identifiers. Line Handling derives occupants from its own tracking state and
selects a restrictive surface command for unknown or inconsistent occupancy.

The three import-flow physical terminals are distinct:
`ReleasedHandoffConfirmed`, `CustomsInspectionConfirmed`, and
`CustomsHoldConfirmed`. They arise only from correlated plant observations.
They do not apply to legitimate DP1 `Outward`, `Rework`, or `ManualHandling`
terminal routes.

This decision extends ADRs 0016, 0021, 0022, 0038, and 0039. It supersedes only
any reading of the Slice 2 serial completion facts as physical handoff or of
serial v1 as an acceptable integrated-runtime fallback.

## Consequences

The two equipment controllers can be reconciled without merging their truth
domains. Recovery is more explicit and can reduce availability, but an x-ray
or transport success cannot manufacture position or release.

## Verification

Contract and scenario tests cover duplicate and conflicting operations,
response loss, device restart, stale owner epoch, torn snapshots, candidate
overflow, handoff mismatch, unknown DP2 occupancy, collateral diversion, and
all three physical import terminals.
