# ADR 0010: Load Versioned Destination Policy

Status: Accepted (2026-08-10)

## Context

Prohibitions, restrictions, dangerous-goods controls, and quarantine treatment
vary by destination, jurisdiction, date, item facts, and evidence. A global
hard-coded list would quickly become both incomplete and falsely authoritative.

## Decision

Destination controls are supplied as versioned, immutable policy packs. A pack
is scoped by jurisdiction, destination, effective interval, source provenance,
and approval. Rules return named requirements such as evidence required,
remote review, manual inspection, outward routing, or no automatic release.

The core evaluates a supplied pack deterministically; it never downloads or
silently updates policy. The shell validates signatures or approval metadata,
effective dates, schema version, and internal consistency before activation.

A missing, expired, corrupt, or inapplicable required pack prevents automatic
release for the affected scope. A small public or synthetic seed pack may be
used for tests, but it is labelled incomplete and has no production authority.

## Consequences

Rules can change without code changes while remaining replayable. Policy-pack
governance, distribution, and approval need explicit operational ownership.

