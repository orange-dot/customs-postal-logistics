# ADR 0044: Correlate Postal Controller And Plant Handoff

Status: Accepted (2026-08-12)

## Context

After `ReleasedHandoffConfirmed`, postal recognition selects a logical route
and the postal controller prepares a route cell. Neither recognition nor
controller acceptance proves that the item reached a physical port. The
postal controller does not report a line `TransitId`, while the integrated
plant and the Center Runtime already share fenced line ownership. A late
restriction can also race with the first irreversible actuator effect.

## Decision

`Postal Sorting` owns `PostalSortCaseId`, `ReadObservationId`,
`PostalOperationId`, `RouteIntentId`, sort-plan identity, routing codes,
logical destinations, and postal physical ports. One postal case is admitted
for one durable `(HandlingCaseId, TransitId)` pair only after the line mailbox
observes the existing handling case and postal identifier,
`ReleasedHandoffConfirmed`, exactly one coherent postal-surface occupant, no
active restriction, and an available controller slot.

Recognition outcome, exception reason, route progress, and physical outcome
remain separate dimensions. No-read, ambiguity, timeout, identity mismatch,
unknown routing code, missing plan, controller acceptance, or controller
failure is a physical terminal. Only a complete, correlated plant readback
can produce `PlannedRouteConfirmed` or `ExceptionRouteConfirmed`; every
incomplete or contradictory tuple produces `ReconciliationRequired`.

The line mailbox remains the only writer of the line aggregate and the only
authority that can claim a physical effect. The restriction linearization
point is one PostgreSQL transaction that rechecks the owner lease and epoch,
line and postal revisions, restriction state, pinned-plan validity, and
topology digest; changes the postal case to `DispatchAuthorized`; claims
exactly one pending effect; and records both line and postal history. The
dispatcher receives only an already claimed effect and makes no business
decision.

Mailbox commit order decides a restriction race. A restriction committed
before authorization cancels the pending positive effect and clears a
prepared controller before selecting the exception path. A restriction
committed after authorization appends a `RetrievalRequired` control episode,
even if transport delivery is uncertain. Recovery preserves that order and
replays causal inbox messages idempotently.

Postal Equipment v1 is one bidirectional, four-byte big-endian length-framed
TCP stream with a 64 KiB UTF-8 JSON body limit. It carries prepare and clear
operations, targeted status queries, owner and device epochs, source sequence,
operation identity, canonical payload hash, and replay cursor. Its operation
ledger is separate from the Modbus physical-effect ledger. Unknown status,
history gaps, changed device epoch, conflicting identity, and uncertain
transport require status/readback reconciliation rather than blind resend.

Integrated Modbus v3 extends the v2 DP1/x-ray/DP2 profile without changing the
v1 or v2 fixtures. It adds typed planned and exception route commands,
acknowledgement provenance, postal occupancy, observed port, independent
confirmation bits, and wrong-route, full-chute, occupancy, and plant-fault
signals. The plant never supplies `TransitId`; the line aggregate derives the
single expected occupant. A physical confirmation requires matching handling
case and transit, postal case and route intent, case revision, owner epoch,
command sequence, effect and payload hashes, profile identity/version/digest,
stable plant epoch, a strictly newer coherent snapshot, exactly one expected
occupant, equal expected and observed ports, the correct confirmation bit,
and no fault bit.

Controller capacity is one from accepted preparation until a confirmed
`ClearPostalRoute`. Physical route confirmation moves the case to
`ControllerClearPending`; it does not make the slot ready. Restart while
prepared or clearing, and an unknown clear after restart, require
reconciliation. Connection, plan, slot, and business readiness are reported
separately.

This decision extends ADRs 0016, 0021, 0025, 0026, 0027, 0039, 0042, and
0043.

## Consequences

The runtime can distinguish controller knowledge from physical truth and can
settle restriction races without dispatcher timing. Availability may be
reduced after an epoch change or uncertain status, but a protocol response can
never manufacture route confirmation or free controller capacity.

## Verification

Pure-domain checks cover separated state dimensions and both restriction
orders. Postal TCP and Modbus v3 probes cover framing, retry/conflict,
replay/gap/reorder, response loss, restart, stale owner, capacity, and plant
faults. Real PostgreSQL checks cover causal inbox conflict and atomic
authorization/claim. Compose evidence reads the final postal/line state,
history, operation ledgers, plan ledger, and effect provenance from
PostgreSQL.
