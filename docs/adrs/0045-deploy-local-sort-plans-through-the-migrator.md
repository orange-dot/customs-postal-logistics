# ADR 0045: Deploy Local Sort Plans Through The Migrator

Status: Accepted (2026-08-12)

## Context

Postal routing needs a versioned local mapping from recognised routing codes
to logical destinations and reviewed physical ports. Reading a mutable plan
file inside the host would make recovery depend on ambient filesystem state,
permit two owners to select different rules, and weaken the transactional
dispatch recheck. The `SQ-005` bulk exchange capability is a later integration
and cannot be pulled into the first postal-sorting slice.

## Decision

A sort plan is a local deployment input owned by `Postal Sorting`. The
dedicated database migrator exposes explicit `sort-plan import` and
`sort-plan revoke` commands. It validates and writes the plan into PostgreSQL;
the Center Runtime never reads a plan file and has no in-memory or filesystem
fallback.

The canonical semantic projection contains schema version, `CenterProfileId`,
profile topology digest, plan ID and version, the UTC half-open effective
interval, and every canonical routing-code, logical-destination, and physical-
port entry. Strings follow field-specific trimming and Unicode NFC rules,
timestamps use one UTC round-trip representation, properties follow schema
order, entries sort by canonical routing code, and duplicate or unknown JSON
properties are rejected. The checksum is lowercase SHA-256 over the canonical
UTF-8 projection. C# and Go implementations share golden vectors.

PostgreSQL enforces a unique plan key and routing code, idempotent import for
the same key and checksum, conflict for the same key with another checksum,
and no overlapping interval anywhere in one `CenterProfileId` scope. The
topology digest and every planned port must belong to the reviewed centre
profile. The exception port belongs to that profile, not to a sort plan, and
remains available when recognition or plan selection fails.

A case pins the selected plan key, checksum, interval, status, routing code,
logical destination, physical port, and topology digest. Dispatch
authorization rechecks the current plan ledger status, interval, checksum,
and topology digest in the same transaction that claims the effect. Plan
status history is append-only: import appends `Published`, emergency disable
appends `Revoked`, and a revoked version is never reactivated. Deployment of a
replacement requires a new version.

This lifecycle is local configuration deployment only. It does not implement
`SQ-005` upload/download packages, reference-data exchange, manifests, lots,
statistics, result packages, or validation reports. It extends ADRs 0010,
0025, 0028, 0036, 0040, and 0043.

## Consequences

Every route and physical effect retains reproducible plan provenance, and
database loss fails closed. Operators must import and validate a plan before
postal business readiness can become true. Emergency revocation can reduce
availability immediately and intentionally.

## Verification

Golden-vector checks prove cross-language canonicalization. Real PostgreSQL
tests cover fresh import, duplicate, checksum conflict, overlapping interval,
unreviewed topology or port, expiry, revocation, append-only history, and
dispatch-time revalidation. The Slice 4-to-5 migration preserves confirmed v2
effects and marks every nonterminal v2 effect `ReconciliationRequired` with
explicit v2 profile provenance; it never re-encodes one as v3.
