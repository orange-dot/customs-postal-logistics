# ADR 0021: Make DP2 A Set-Valued Release Boundary

Status: Accepted (2026-08-10)

## Context

DP2 is both the physical diverter and the boundary between customs control and
released onward handling. A real diverter surface can affect several nearby
items with one actuation, so a per-item confirmation would misrepresent what
happened.

## Decision

Line Handling owns a versioned `DecisionSurfaceSnapshot` containing the set of
transits physically present at DP2. Customs Control provides a release
evaluation for each identified handling case. Every release authorisation must
include jurisdiction, authority, effective time, evidence basis, and case
identity.

The line owner derives one `Dp2CommandDecision` for the surface. If any occupant
requires diversion, or any occupant is unknown, stale, uncorrelated, or lacks a
usable release authorisation, the surface receives the restrictive command.
There is no per-item command fiction when the equipment cannot realise one.

`Dp2Confirmation` records command ID, surface version, observed time, and the
set of transits actually affected. An otherwise releasable item diverted with a
restricted neighbour receives a `DivertedAsCollateral` physical event; its
customs disposition is not changed to rejected.

Released handoff is recorded only after positive physical confirmation of the
release path. Unknown or missing confirmation produces reconciliation/hold, not
release. Logical commands and confirmations are mapped to equipment wire values
only in the site adapter.

## Consequences

The audit describes the machine's real set-valued action and prevents a legal
status from being inferred from collateral movement. Conservative diversion may
reduce throughput but preserves the release invariant.

