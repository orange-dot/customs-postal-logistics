# ADR 0024: Model Outward Exceptions As Non-Import Routes

Status: Accepted (2026-08-10)

## Context

Some registered items are missent, open transit, or subject to return. They may
physically appear in the installation but must not silently enter the normal
domestic import/release flow. Damage is a different fact and can coexist with
any of these reasons.

## Decision

Model `OutwardReason` as a closed union with at least `Missent`, `OpenTransit`,
and `SubjectToReturn`. Keep `DamageCondition` independent rather than treating
damage as an outward reason.

Registration mapping preserves these facts with provenance. The earliest safe
line decision, including DP1, may select the `Outward` destination. An outward
item does not require an invented import-clearance result and is never handed
to the normal released downstream sorter.

Site topology maps `Outward` to the approved export/return handling route. If
that route is unavailable or the reason is conflicting/uncertain, the item goes
to `ManualHandling` or controlled hold; it never falls through to release.

The audit records who or which verified contract supplied the outward reason,
when it became effective, the physical route, and any later reconciliation.

## Consequences

Postal redirection is represented honestly and the shared destination model is
complete. Deployments need an approved outward route and operating procedure.

