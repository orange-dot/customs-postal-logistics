# ADR 0015: Model Customs Decisions Asynchronously

Status: Accepted (2026-08-10)

## Context

Automatic assessment can exist before DP1, x-ray evidence appears later, and a
remote or manual authority statement may arrive after the item has moved. A
conveyor cannot pause indefinitely while a network or person decides.

## Decision

Customs Control records an append-only lifecycle of evidence, requirements, and
attributed authority statements. Each statement carries handling case,
jurisdiction, source authority, action time, received time, evidence references,
and contract/policy version. Ordering uses explicit source semantics; receive
order alone is not authority.

Line Handling never waits synchronously for a remote customs response. At each
physical deadline it evaluates the latest valid state. Missing, stale,
conflicting, unauthenticated, or still-pending authority selects a non-release
route.

Late information follows one of three regimes:

- before DP2 confirmation, it may change the requested route if the command can
  still be safely replaced;
- after diversion to inspection/hold, it updates the case and may authorise a
  later controlled handoff; or
- after confirmed release, it cannot rewrite history and raises a late-decision
  incident for an authorised follow-up process.

SLA durations are versioned operator policy. Missing SLA policy never creates a
release default.

## Consequences

The physical line remains available during slow decisions and every late state
has defined treatment. The system needs durable correlation and incident
handling.

