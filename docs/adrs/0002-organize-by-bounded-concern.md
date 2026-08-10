# ADR 0002: Organize By Bounded Concern

Status: Accepted (2026-08-10)

## Context

The installation is one physical system, but registration, line handling,
x-ray evidence, customs authority, and downstream sorting have different
vocabularies and owners. Organising only by technical layer would allow
registration DTOs, actuator registers, and customs decisions to become one
shared model.

## Decision

The solution is split first by bounded concern and then, where useful, by
functional core and imperative shell:

- Registration integration and registration snapshots;
- Line Handling and physical topology;
- X-ray correlation and evidence references;
- Customs Control and authority lifecycle;
- Routing/Handoff; and
- external adapters and host composition.

Domain projects contain deterministic rules and domain data. Application code
coordinates ports. Adapter projects own databases, transports, vendor schemas,
hardware registers, retries, and clocks. Dependencies point inward; domain
projects do not reference adapter or host projects.

One public domain or contract type is declared per file. Generated sources,
small private nested implementation types, and tightly coupled test fixtures
are exempt. Folder names reflect concern and ownership rather than a generic
`Helpers` or `Models` bucket.

## Consequences

The product remains deployable as one installation while changes stay local to
their concern. Cross-concern concepts need explicit translation rather than a
large shared DTO model.

