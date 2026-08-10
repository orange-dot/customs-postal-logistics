# ADR 0014: Model Fiscal And Sanctions Capability Seams

Status: Accepted (2026-08-10)

## Context

Jurisdiction-specific fiscal treatment and sanctions screening may be required,
but this repository has no authority to invent tax rules, sanctions lists, or
production screening coverage.

## Decision

The application exposes explicit `FiscalPolicy` and `SanctionsScreening`
capabilities. Their requests carry jurisdiction, effective time, relevant typed
facts, policy version expectations, and a minimum-data projection. Their
operation-specific outcomes distinguish cleared/not-applicable, requirement or
match, unavailable, unsupported, stale, and indeterminate states.

The first slice ships the seams, deterministic fakes, and failure behaviour; it
does not ship a production duty engine or claim sanctions coverage.

Deployment policy states whether each capability is required for a given
jurisdiction. When required capability or current policy is absent, unhealthy,
or indeterminate, automatic release is prohibited. There is no permissive
fallback.

## Consequences

Future integrations have a stable safety boundary without overstating present
coverage. Production enablement requires separately approved policy and data
providers.

