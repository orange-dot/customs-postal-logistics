# ADR 0001: Record Architecture Decisions

Status: Accepted (2026-08-10)

## Context

This product combines regulated decisions, asynchronous external systems, and
physical automation. A code change can alter both a legal release boundary and
the movement of real items. Important decisions need durable rationale and an
explicit supersession trail.

## Decision

Architecture decisions live in `docs/adrs/` and are indexed in
`docs/adrs/index.md`.

Each ADR records its status, context, decision, consequences, and verification
or operational gate. Closed statuses are `Accepted`, `Rejected`, and
`Superseded`. Accepted ADRs are immutable apart from typo or link corrections;
a material change requires a new ADR that names the decision it supersedes.

An accepted ADR is a binding design constraint, not evidence that code has
already implemented it. Implementation claims must point to current tests or
artifacts.

## Consequences

Decision history remains reviewable and the frozen predecessor can stay
unchanged. The cost is a small documentation step whenever a foundational
choice changes.

