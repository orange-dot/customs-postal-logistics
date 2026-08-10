# ADR 0037: Use Layered Container Simulation Profiles

Status: Accepted (2026-08-10)

## Context

Fast deterministic tests, one-centre adapter integration, and a network of many
centres have different orchestration needs. Requiring Kubernetes for every
developer loop would slow local work, while a single-process model cannot prove
container boundaries, Core quorum behaviour, inter-centre outages, or rolling
recovery.

Containers should represent process and failure boundaries, not every simulated
physical object.

## Decision

Provide three compatible execution profiles over the same scenario and
contract model:

1. **In-process profile:** hosts domain models, controller logic, plant, and
   external simulators in one test process with virtual time. It is the
   canonical fast deterministic and property-test profile.
2. **Docker centre profile:** uses Docker Compose as the canonical local
   integration environment for one complete centre. The real Center Runtime,
   Controller/PLC Emulator, Plant Simulator, X-ray Emulator, Independent
   Control Simulator, Postal Equipment Emulator, required data/authority
   simulators, network-package simulator, web console, and evidence collector
   run across their declared process boundaries.
3. **Kubernetes network profile:** deploys multiple autonomous centres, a
   quorate Network Core, inter-centre exchange, external simulators, scenario
   coordination, and evidence collection. It is the canonical distributed,
   resilience, version-skew, and scale profile.

A Kubernetes scenario selects detailed or lightweight plant fidelity per
centre. This allows a few centres to run the complete sensor/motor model while
many additional centres exercise journeys, custody, exchange, and Core
projections. The same scenario may request detailed plants everywhere when
capacity permits; business contracts do not change with fidelity.

Sensor, motor, diverter, and item entities remain inside a Plant Simulator.
They never become pods or containers. A separate container is justified by a
real adapter, protocol, lifecycle, trust, resource, or failure boundary.

For deterministic distributed scenarios, a Scenario Coordinator owns logical
time and advances it only through an explicit synchronization protocol with
participants. Pod scheduling and wall clocks cannot decide event order. Load,
resource-pressure, restart, and rolling-upgrade runs use wall-clock mode and are
labelled accordingly.

The network profile supports scheduled process termination, restart, delay,
loss, duplication, reordering, partition, Core quorum loss, centre isolation,
storage unavailability, resource pressure, and version skew. Fault injection
is part of the scenario timeline and evidence bundle, not an undocumented
operator action.

All profiles are isolated non-production deployments with synthetic identities,
trust, and data. They cannot load production profiles, secrets, endpoints, or
authority roots. Concrete container images, Kubernetes packaging, network-fault
tooling, and telemetry products are implementation choices constrained by
these semantics.

## Consequences

Developers get a short local feedback loop and a faithful one-centre lab, while
the same contracts scale to many-centre recovery exercises. Distributed
determinism requires coordination overhead, and Kubernetes results must state
whether they used virtual-time proof or wall-clock operational mode.

## Verification

One checked-in scenario must produce equivalent domain decisions and physical
invariants in the in-process and Docker profiles. Network scenarios cover
centre restart, WAN partition, Core quorum loss, delayed exchange, expiry of a
network package, and recovery without false release. Deployment tests prove no
profile creates one container per physical entity or accepts production trust
material.
