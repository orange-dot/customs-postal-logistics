# ADR 0006: Use Operation-Specific Outcomes

Status: Accepted (2026-08-10)

## Context

A universal `Result<T, TError>` makes unrelated operations appear to share the
same failure vocabulary. At a regulated or physical boundary, callers need to
know whether a state is absent, malformed, ambiguous, stale, denied, deferred,
or caused by infrastructure failure.

## Decision

Each domain or application operation defines a named outcome union containing
only its legal cases. Examples include `IdentityResolution`, `Dp1Assessment`,
`ReleaseEvaluation`, and `RegistrationUpdateOutcome`.

A shared generic result wrapper is prohibited in public domain and application
contracts. Small internal algorithms may use framework types or private helper
results when those values do not escape their implementation.

Expected business and control-flow outcomes are values. Unexpected adapter,
programming, or resource failures may be exceptions and are translated at the
owning shell boundary. Cancellation remains cancellation and is not converted
to a business rejection.

## Consequences

Call sites are more verbose but their obligations are visible. Telemetry can
classify expected outcomes separately from operational faults.

