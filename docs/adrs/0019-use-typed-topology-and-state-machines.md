# ADR 0019: Use Typed Topology And State Machines

Status: Accepted (2026-08-10)

## Context

The physical installation has branches and a refeed cycle, while the customs
lifecycle is asynchronous and can continue after an item leaves the immediate
decision surface. A single linear stage list cannot truthfully model both.

## Decision

Use two explicit models:

- a code-defined, typed directed graph for physical stations, transitions, and
  named destinations; and
- a separate state machine for the customs/evidence lifecycle.

The physical graph may contain only reviewed cycle edges such as refeed. Each
cycle has an external bounded-attempt policy and a safe exit. Topology
validation proves that every station can reach a safe destination, release
edges cross DP2, and no unbounded cycle exists.

A site profile selects and parameterises supported nodes and edges but cannot
invent new executable node kinds from YAML or a database. Adding a stage kind,
transition meaning, or customs state requires code, tests, and an ADR review.

The downstream sorter is represented as a terminal handoff adapter. Its
internal OCR and sorting graph are not imported into this topology.

The topology and lifecycle versions used for a decision are retained for
replay.

## Consequences

The model reflects real branching and late customs state without becoming a
general-purpose workflow engine. Site variation is deliberately constrained to
a verified vocabulary.

