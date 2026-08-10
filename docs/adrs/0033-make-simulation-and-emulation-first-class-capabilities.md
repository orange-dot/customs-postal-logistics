# ADR 0033: Make Simulation And Emulation First-Class Capabilities

Status: Accepted (2026-08-10)

## Context

The product controls a physical postal-customs centre, but development cannot
assume access to a conveyor, x-ray station, sorting equipment, or every external
authority. Mocks around individual methods cannot demonstrate timing,
correlation, physical confirmation, late decisions, or multi-centre recovery.

Simulation is therefore required for implementation and operational evidence,
not merely for demonstrations. It must exercise the real product boundaries
without creating an alternative set of business rules.

## Decision

Simulation and emulation are first-class public capabilities in this
repository. They are versioned, reviewed, tested, and documented with the
production contracts they exercise. They are never implicit production
fallbacks.

Use three complementary levels:

1. **Domain simulation** runs deterministic models through typed in-process
   ports for fast scenario, property, and state-machine tests.
2. **Equipment and external-system emulation** runs out of process and exposes
   the same public boundary used by the corresponding real adapter.
3. **Distributed system simulation** deploys real Center Runtimes, Network Core
   components, and emulators across container/network failure boundaries.

The Center Runtime remains the system under test. It does not branch to
simulation-specific customs, routing, custody, or release logic. A simulator
supplies observations and accepts commands through a port; the same domain
composer and line owner process those facts in real and simulated environments.

Every simulated observation, authority statement, command acknowledgement, and
physical confirmation is associated with an explicit `SimulationRunId` and
environment provenance at the boundary. Simulated evidence cannot be mistaken
for production evidence or imported into a production trust domain.
`SimulationRunId` is simulation-envelope and evidence metadata; it does not add
a simulation-only field to a production business message.

Simulation capability is enabled only by an explicit non-production deployment
profile. Production startup rejects simulator endpoints, simulator trust roots,
and simulation-control APIs. An unavailable real dependency cannot cause a
production runtime to substitute an emulator.

The public repository contains only generic contracts, synthetic scenarios,
and sanitised fixtures. Historical protocol implementations and real evidence
may be exercised through private adapter packs outside the repository, as
defined in ADR 0035.

## Consequences

The team can develop and demonstrate physical and distributed behaviour without
the real installation, and failures become replayable. Simulation code becomes
a maintained product surface and must not drift into a second implementation
of business policy.

## Verification

Architecture tests ensure simulator projects depend on public ports and cannot
be referenced by production domain modules. Deployment tests prove production
profiles reject simulation capabilities and trust material. Contract tests run
the same boundary suite against in-process models and out-of-process emulators.
