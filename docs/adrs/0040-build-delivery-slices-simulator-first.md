# ADR 0040: Build Delivery Slices Simulator First

Status: Accepted (2026-08-10)

## Context

The product depends on physical equipment and external systems that are not
available during normal development. If the product-side consumer is written
first, its tests tend to grow mocks around accidental implementation details.
The later simulator then has to imitate those mocks instead of independently
exercising the accepted equipment or authority boundary.

Building every possible emulator up front would create a different problem: a
large speculative platform with no product slice to constrain it. Delivery
needs a repeatable order that is simulator first but still vertical and
incremental.

## Decision

Every delivery slice identifies its product systems under test and the
unavailable dependencies it must simulate or emulate. For each such dependency,
work proceeds through these gates in order:

1. **Contract ready:** define the smallest typed semantic port, synthetic wire
   profile where applicable, scenario boundary, failure vocabulary, and
   evidence claims required by the slice.
2. **Simulator ready:** implement the simulator or emulator, its independent
   reference driver, normal and failure behaviour, public conformance suite,
   non-production isolation, and evidence output. It must run without the
   product consumer it is intended to test.
3. **Product ready:** implement the real product component and adapter against
   the accepted contract. Product projects may depend on contracts but never
   on simulator projects or simulator-only schemas.
4. **Slice accepted:** run the real product with the ready simulators through
   checked-in scenarios and produce complete evidence bundles with invariant
   verdicts.

Product behaviour or adapter implementation that consumes an unavailable
dependency does not begin before that dependency passes its simulator-ready
gate. Contract work, repository scaffolding, evidence tooling, and independent
reference drivers may precede or accompany simulator implementation.

Simulator-first does not make a simulator the source of business truth. The
accepted ADRs and public contracts define semantics. A simulator supplies
observations, physical behaviour, authority statements, or protocol responses;
it cannot reimplement Center Runtime or Network Core decisions. ADR 0038's
system-under-test boundary remains binding.

Only simulators required by the current slice are built. Later x-ray, Matrix,
authority, postal, EDI, exchange, and multi-centre slices repeat the same
sequence rather than waiting for one universal simulation platform.

Every slice backlog names:

- the experiment boundary and claims it can and cannot support;
- a dependency-ordered work list and an explicit simulator-ready gate;
- one canonical repository-root acceptance command;
- the expected artifacts before execution;
- deterministic and protocol/operational evidence lanes when both are needed;
  and
- remaining production, hardware, policy, or scale unknowns.

No scenario is reported as passing until the referenced run exists and its
required manifest, resolved inputs, timeline, invariant verdicts, metrics, and
summary are complete. Generated evidence remains uncommitted unless a small
synthetic reference bundle is deliberately reviewed for publication.

## Consequences

The product is developed against executable peers rather than method mocks,
and protocol and failure assumptions become visible before consumer code makes
them expensive to change. The simulator becomes an early maintained artifact,
so each slice has a larger initial setup cost and must resist adding behaviour
that its current product outcome does not require.

## Verification

Backlog dependency checks and review gates prevent product-consumer tickets
from becoming ready before their required simulators. A standalone simulator
smoke uses an independent reference driver, not the future product adapter.
Architecture tests reject product-to-simulator references. Slice acceptance
runs identify the real product builds, simulator builds, scenario, profile,
clock mode, and invariant results in their evidence bundles. Public-safety
validation rejects private mappings, frames, endpoints, identities, and raw
evidence.
