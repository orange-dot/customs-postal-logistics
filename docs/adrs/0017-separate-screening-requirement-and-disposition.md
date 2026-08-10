# ADR 0017: Separate Screening Requirement And Disposition

Status: Accepted (2026-08-10)

## Context

The inherited proposal mixed the amount of screening an item requires with the
authority's legal disposition. That made `Released` and `Rejected` appear to be
levels on the same scale as x-ray or manual inspection and left some physical
routes undefined.

## Decision

`ScreeningRequirement` is a monotone lattice for one handling case:

`XrayOnly < RemoteInspection < ManualInspection`

Independent rules combine by taking the strongest requirement. A requirement
is never reduced during the handling case; completion is recorded as evidence
rather than rewriting the requirement. Automatic baseline evaluation yields
`XrayOnly` or `RemoteInspection`. Only an escalation yields
`ManualInspection`.

`CustomsDisposition` is a separate, attributed union such as pending,
release-authorised, control-required, or rejected. It is not ordered by the
screening lattice. A release authorisation is usable only when its
jurisdiction, evidence, and requirement prerequisites are satisfied.

Physical routing is evaluated separately:

- usable release authorisation and satisfied requirements may request
  `ReleasedHandoff`;
- pending or control-required state requests `CustomsInspection` or
  `CustomsHold` according to policy; and
- rejection always requests a configured restrictive destination, never an
  implicit wire/register value.

Site adapters map every logical route explicitly. Unknown mappings fail at
startup and cannot fall through to release.

## Consequences

Escalation stays monotone while legal authority and physical movement remain
distinct. More types and explicit mappings replace ambiguous enum arithmetic.

