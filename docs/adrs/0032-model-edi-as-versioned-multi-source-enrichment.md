# ADR 0032: Model EDI As Versioned Multi-Source Enrichment

Status: Accepted (2026-08-10)

## Context

Postal electronic data may be obtained by item identifier from several
external sources. A lookup can return no record, one candidate, several
candidates, contradictory fields, an unavailable service, or a malformed
response. Treating these outcomes as one nullable record would confuse absence
with failure and could silently merge declarations, addresses, or content from
different evidence.

This data helps registration, customs evidence, and postal sorting, but the
lookup service is neither inter-centre transport nor a decision authority.

## Decision

`EDI Enrichment` is a versioned external capability behind anti-corruption
adapters. Its query key is a validated `PostalItemIdentifier`; its
operation-specific result distinguishes at least:

- `NoRecord`;
- `SingleCandidate`;
- `MultipleCandidates`;
- `SourceConflict`;
- `Unavailable`; and
- `InvalidResponse`.

An enrichment candidate contains typed supported data plus per-field source,
source record identity, observed/effective time where available, received time,
and contract version. Declaration, addressing, item-content, and other field
groups retain their provenance. Candidates are not blindly merged across
sources. A deterministic versioned policy may select or combine fields only
when its compatibility and freshness rules are satisfied; otherwise the result
requires explicit data reconciliation.

The logical port may expose a request/response lookup, but a physical line does
not wait on a remote service. A Center Runtime consumes a durable local
snapshot populated by prefetch, cache, or queued lookup work and records the
snapshot version used by each decision. `Unavailable` and `InvalidResponse`
never become `NoRecord`. Stale data remains marked stale.

If current policy requires EDI and no unambiguous, sufficiently fresh candidate
exists, automatic release is prohibited and the item takes the configured
exception or data-resolution path. If EDI is optional for that flow, absence is
recorded and other evidence rules continue; optionality is explicit policy, not
adapter fallback.

EDI Enrichment remains logically separate from the Network Core and
Inter-Center Exchange even if a deployment co-locates gateways or replicated
caches. It carries no customs, interception, sorting, or physical authority.
Restricted schemas and real records remain outside the public repository;
synthetic fixtures describe only the supported public boundary.

## Consequences

The product can use real multi-source postal data without inventing certainty
or coupling a conveyor deadline to a remote lookup. Adapters, cache freshness,
field provenance, and reconciliation require additional implementation and
test effort.

## Verification

Contract tests cover every result case, contract version, stale candidate,
field conflict, and unsupported response. Decision tests prove that unavailable
or invalid service results cannot be interpreted as no record, and that a
required ambiguous enrichment cannot yield automatic release. Offline tests
use only durable local snapshots.
