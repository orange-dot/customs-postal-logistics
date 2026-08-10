# ADR 0018: Treat The Government Feed As An Optional Capability

Status: Accepted (2026-08-10)

## Context

Some installations can receive asynchronous inspection evidence or escalation
from a government-controlled channel. The channel may use a restricted binary
contract, may be unavailable, and is not the same thing as an operator user
interface.

## Decision

Government-feed integration is an optional, site-declared capability behind a
versioned adapter. It may contribute authenticated evidence, requirements, or
authority statements only when the configured contract defines that meaning.
Channel liveness or absence of a message is never a release decision.

The adapter owns framing, decoding, authentication, duplicate detection,
ordering semantics, acknowledgements, and transport health. Domain input is a
sanitised, typed message carrying source authority, jurisdiction, action time,
received time, correlation, contract version, and evidence reference.

Unknown, malformed, unauthenticated, stale, contradictory, or uncorrelated
messages are quarantined and cannot reduce a screening requirement. Control
messages and item data messages have separate outcomes.

Restricted schemas, captures, endpoints, and credentials remain private.
Public tests use synthetic fixtures that exercise fragmentation, duplication,
reordering, invalid input, and reconnect behaviour without reproducing a live
protocol.

When deployment policy requires this capability and it is unavailable, affected
items cannot be released automatically.

## Consequences

The product can model a real integration without making it universal or
publishing sensitive details. A production adapter requires controlled contract
material and independent conformance testing.

