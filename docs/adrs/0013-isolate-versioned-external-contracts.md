# ADR 0013: Isolate Versioned External Contracts

Status: Accepted (2026-08-10)

## Context

The real installation exchanged registration records, images, status queries,
customs decisions, equipment commands, and downstream handoffs through several
contract styles. Preserved contract material and later implementations can
differ. Generated proxy types, string response codes, and vendor frames are not
safe domain models.

## Decision

Every external system has a versioned anti-corruption adapter. The adapter:

1. validates the supported wire/schema variant;
2. records correlation, action time, operator/workstation or system actor, and
   contract version;
3. maps wire values to operation-specific boundary outcomes;
4. parses valid values into domain types; and
5. maps requested effects back to the exact supported contract.

Registration integration supports the contract lifecycle rather than a single
lookup: initial registration, later enrichment, image submission, bag/item
queries, cancellation, status/history, and health where the deployed variant
provides them. Unsupported operations are explicit capabilities, not stubs that
pretend success.

Reliable outbound integrations use a transactional outbox or an equivalent
durable ledger with idempotency. A message is marked delivered only after the
port-specific acknowledgement. Exceptions, timeouts, and unknown responses do
not mark it sent. Inbound commands are deduplicated without losing their audit
history.

Restricted schemas and infrastructure details are not committed. Sanitised
synthetic fixtures and contract tests prove the public adapter boundary.

## Consequences

Contract drift is contained and delivery claims are truthful. Each supported
variant needs mapping, fixtures, and conformance tests.

