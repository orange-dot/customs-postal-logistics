# ADR 0005: Use Unions For Closed Domain Alternatives

Status: Accepted (2026-08-10)

## Context

Decision points have small, closed sets of outcomes. Nullable enums, booleans,
and marker interfaces allow states that the compiler cannot check exhaustively.
C# 15 unions provide the intended closed vocabulary but a union's stored value
can still be `null`.

## Decision

Use C# 15 unions for closed domain alternatives whose cases carry different
data. Use a simple enum only for data-free, wire-independent values where an
unknown numeric value cannot enter the domain unchecked.

Every domain `switch` over a union must name every case and must explicitly
handle `null` when the compiler permits it. A discard arm (`_`) or `default`
arm is prohibited because it masks newly added cases. Null is converted to a
named fail-closed outcome or rejected at the boundary; it never implies success
or release.

Union types do not cross transport or persistence boundaries directly.
Versioned DTOs are mapped explicitly to and from domain cases.

Analyzer checks and compile-time fixtures will enforce the no-discard rule and
demonstrate that adding a case breaks consumers until they are updated.

## Consequences

Domain alternatives are explicit and additions become visible compile errors.
The model depends on a preview compiler and requires deliberate boundary
mapping.

