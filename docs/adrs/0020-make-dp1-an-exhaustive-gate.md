# ADR 0020: Make DP1 An Exhaustive Gate

Status: Accepted (2026-08-10)

## Context

DP1 receives a physical transit, measurements, and several scanner candidates.
The real system attempted registration lookup for each candidate and admitted
only an unambiguous registered item. Legacy retry counters and time thresholds
were inconsistent and cannot be treated as authoritative policy.

## Decision

DP1 evaluates typed inputs from Line Handling and Registration. Its assessment
is a closed union containing:

- `Clear` with one resolved handling case and selected external identifier;
- `Outward` with a postal outward reason;
- `OutOfBand` with failed physical constraints;
- `Ambiguous` with more than one distinct matching handling case;
- `NotReady` with explicit registration-readiness reasons;
- `Unidentified` with no matching registered handling case;
- `TrackingLost`; and
- `EquipmentUnavailable`.

Candidate absence and registration lookup outcomes are explicit. The current
physical item already has a local handling case. Multiple read aliases that
resolve to the same registered case are one match; matches to different
registered cases are ambiguous. Switches name every case and explicit `null`;
discard/default arms are prohibited.

`Clear` continues to the x-ray station and supplies the correlated selected
identifier. `Outward` requests the outward route. Out-of-band, ambiguous,
tracking-lost, and equipment-unavailable cases request a safe manual route.

Only `NotReady` and `Unidentified` may request automated refeed, and only under
an approved, versioned `RefeedPolicy`. The policy defines eligible reasons,
cooldown, reason limits, total limit, and terminal route. Every attempt creates
a new `TransitId` under the same `HandlingCaseId` and updates a reason-aware
ledger. With no approved production policy, automated refeed is disabled.


DP1 records registration and physical facts but does not originate customs
authority.

## Consequences

Every DP1 state has one visible treatment and refeed cannot loop silently. An
operator must approve numeric refeed policy before production enablement.
