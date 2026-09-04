# Architecture Baseline

Status: Accepted baseline (2026-08-15)

## System boundary

This is one postal-customs logistics product deployed across many physical
processing centres. Each centre is autonomous for real-time operation. The
x-ray station and postal sorter are parts of its material-handling flow even
when their controllers and protocol adapters run separately.

The Network Coordination Core is logically central and physically distributed.
It governs network packages and builds cross-centre projections, but it is not
in an actuator path and is not an item-control authority.

```mermaid
flowchart TB
    A[Customs and independent authorities]
    E[EDI enrichment sources]
    C[Distributed Network Coordination Core]
    X[Durable Inter-Center Exchange]
    C1[Autonomous Center Runtime A]
    C2[Autonomous Center Runtime B]
    CN[Autonomous Center Runtime N]

    C -. approved plans, registry, trust and schemas .-> C1
    C -. approved plans, registry, trust and schemas .-> C2
    C -. approved plans, registry, trust and schemas .-> CN
    C1 <--> X
    C2 <--> X
    CN <--> X
    X --> C
    A -. attributed source statements .-> X
    E -. versioned enrichment .-> C1
    E -. versioned enrichment .-> C2
    E -. versioned enrichment .-> CN
```

No arrow from the Core is an actuator command. Centres consume locally verified
packages under explicit validity and offline rules.

## Centre flow

```mermaid
flowchart LR
    R[Registration] --> I[Induction]
    I --> D1[DP1]
    D1 --> XR[X-ray station]
    XR --> D2[DP2]
    D1 --> RW[Rework or manual handling]
    D1 --> O[Outward / export]
    D2 --> CI[Customs inspection or hold]
    D2 --> H[Authorised handoff]
    H --> PS[Postal identification and sorting]
    PS --> DS[Dispatch or local destination]
    PS --> PE[Postal exception]
    RW --> I

    R -. registration facts .-> CC[Customs Control]
    XR -. x-ray evidence .-> CC
    ED[EDI Enrichment] -. attributed data snapshot .-> CC
    IC[Independent Control] -. control statement .-> DC[Decision Composer]
    CC -. authority statement .-> DC
    PS -. positive sort proposal .-> DC
    DC -. effective route .-> D2
    DC -. intercept or retrieve .-> PS
```

The diagram is logical, not a site layout. A `CenterProfile` maps typed nodes
and named destinations to supported local equipment. Import is the first
sorting implementation slice; the model also supports domestic and inter-centre
ingress without giving those flows customs semantics they do not have.

## Governed configuration

The product separates a stable execution vocabulary from operator- and
site-specific operational choices. Configuration is delivered through the
governed supply chain defined in
[Configuration-driven integration](configuration-driven-integration.md) and
[ADR 0046](adrs/0046-govern-configuration-as-versioned-operational-releases.md).

```mermaid
flowchart LR
    S[Normative, operator, site and equipment inputs]
    A[Typed artifact authoring and review]
    V[Validation, simulation and behavioural diff]
    P[Authenticated approval and publication]
    R[Immutable Operational Configuration Release]
    C[Autonomous Center Runtime]
    I[Semantic intent]
    E[Equipment adapter and plant]
    F[Physical confirmation and audit]

    S --> A
    A --> V
    V --> P
    P --> R
    R -. local verification, staging and activation .-> C
    C --> I
    I --> E
    E --> F
    C --> F
```

An `OperationalConfigurationRelease` is a data-only manifest over exact,
immutable mapping, policy, `CenterProfile`, plan, topology, contract, trust,
and approval versions. Those artifacts retain distinct owners; they are not a
deep-merge hierarchy in which a local value silently overrides a normative or
operator rule. Every required reference and safe destination must resolve
before activation, and incompatible, ambiguous, incomplete, expired, or
unverified input makes the affected positive flow unready.

Centres independently verify, stage, and atomically activate a complete
release. They do not synchronously consult the publication service when making
an item or actuator decision. A control episode or route intent pins the exact
release and artifact versions it used. The protected decision before an
irreversible physical effect revalidates relevant status, validity, topology,
plan, ownership, and active restrictions.

Configuration can select only code-defined capabilities and typed workflow
primitives. It cannot introduce scripts, new topology or lifecycle kinds,
authority, direct state mutation, a substitute for physical confirmation, or a
way around equipment safety. A candidate may be evaluated in non-actuating
shadow mode, but shadow output is neither authority nor physical evidence.

Correction and rollback are new releases in append-only history. Revocation
prevents new positive effects in its scope and moves unresolved work to a safe
exception or reconciliation path; it cannot rewrite a completed decision or
physical movement.

## Bounded concerns

`Registration` owns registration contracts and lifecycle, field-level source
state, container association, and readiness observations. It does not own
movement or customs authority.

`Line Handling` owns induction, transit identity, station occupancy,
predictive tracking, actuator commands, confirmations, refeed accounting, and
physical destinations. Its line-control module owns conveyor sequencing and
the Modbus TCP field-I/O adapter. It is the single application writer for
mutable state and actuator requests on each physical line.

`X-ray` owns acquisition requests, evidence references, and correlation with a
line transit and handling case. Image bytes and vendor protocols stay outside
the domain model.

`EDI Enrichment` obtains versioned postal electronic data, preserves source and
field provenance, and distinguishes absence, ambiguity, conflict,
unavailability, and invalid response. It supplies evidence, not authority.

`Customs Control` owns screening requirements, evidence, attributed customs
statements, decision history, and release authorisations. The product records
authority; it does not invent it.

`Independent Control Integration` owns versioned external mapping and the
history of attributed independent control statements, including an authorised
requirement for interception or manual inspection. A separate sort proposal
from the same integration is postal information, not control authority.

`Decision Composition and Routing` derives active requirements and an effective
logical route from immutable source statements, current position, custody,
policy, and physical truth. It is deterministic and does not mutate source
decisions.

`Postal Sorting` owns postal-routing observations, recognition state, sort
plans and proposals, controller ports, command and confirmation history,
exceptions, and retention. It never creates customs release.

`Inter-Center Exchange` owns dispatch-oriented message contracts, outbox and
inbox delivery, idempotency, source attribution, gap handling, and replay. A
delivery acknowledgement is not a business or physical outcome.

`Network Coordination Core` owns committed centre registry, capability, trust,
schema, and approved network-plan versions. Its journey and analytics
projections are non-authoritative views of centre-owned facts. Network plans
constrain permitted destination centres and services; local centre sort plans
select equipment, and only the Center Runtime selects a live item route.

## Authority and consistency

| Subject | Authoritative source | Explicit non-authority |
|---|---|---|
| Sensor, position, actuator, and confirmation facts | Local Center Runtime | Core, analytics, message acknowledgement |
| Customs statement | Attributed customs authority | Centre inference, Core, Postal Sorting |
| Independent control statement | Attributed independent authority | Centre inference, Core, analytics |
| Positive postal sort proposal | Postal Sorting under an approved plan | Customs release or physical confirmation |
| Dispatch departure | Sending centre | Receiver and Core projection |
| Physical receipt | Receiving centre | Sender and Core projection |
| Network package publication | Quorate Core after authenticated approval | An individual centre or analytics result |
| Analytic finding or proposal | No operational authority | Item-level hold, intercept, or release |
| Simulated statement or physical event | Named simulator inside one `SimulationRunId` | Production evidence, authority, or confirmation |

Local physical state is strongly serialized per line. Core control-plane
publication uses quorum. Cross-centre facts, journey views, and analytics are
eventually consistent and preserve source disagreement until reconciliation.
The centres do not participate in one global actuator or item consensus.

## Decision composition

Statements from recognised sources are append-only. Before selecting a route,
a manual-inspection resolution may close only the named business requirements
and evidence versions it adjudicated. A later restrictive statement starts a
new control episode.

The remaining effective priority is:

1. physical safety interlocks and loss of physical truth;
2. active independent interception at the first safe opportunity;
3. active customs or other control restrictions; and
4. a positive postal sort route.

Any active authenticated restrictive statement defeats positive acceptance or
sorting. Missing, stale, ambiguous, contradictory, unauthenticated, or
uncorrelated input selects a restrictive or exception result. Command request,
adapter acceptance, actuator action, and physical confirmation remain separate
facts.

## Interception and retrieval

The execution regime follows confirmed position and custody:

- before DP2, replace or intercept the pending local route when safe;
- at DP2, use the set-valued surface command;
- after DP2 but before dispatch, retrieve at the first controllable postal
  location in the same centre; and
- after dispatch, relay the attributed directive durably so the next centre
  with physical control can intercept at its first safe location.

Normal customs processing ends at authorised, physically confirmed handoff. A
later valid statement opens a new retrieval episode rather than changing
history. The Core can relay the directive but cannot originate it or report it
physically executed.

## Identity and custody

- `PostalItemIdentifier` is an externally assigned, scheme-aware item
  identifier.
- `PostalJourneyId` is the product's cross-centre correlation for one journey;
  it is not a postal identifier.
- `CenterVisitId` identifies one continuous presence at one centre.
- `HandlingCaseId` identifies one local controlled handling case within a
  visit.
- `ControlEpisodeId` identifies one composition and resolution episode.
- `TransitId` identifies one physical induction and passage through a line.
- `ReadObservationId` identifies one scanner observation with zero, one, or
  several candidate codes.
- `PostalSortCaseId` identifies one admitted local postal-sorting case bound
  uniquely to a handling case and transit.
- `RouteIntentId` identifies the planned or exception route intention retained
  through controller and plant correlation.
- `ContainerIdentifier` identifies a physical grouping and is never
  interchangeable with an item identifier.
- `DispatchId` identifies a sender-owned dispatch and manifest.

Custody advances only through positive physical facts:

`SenderCustody → InTransitCustody → ReceiverCustody`

Confirmed sender handoff begins in-transit custody; confirmed receiver receipt
begins receiver custody. A manifest, command, or message acknowledgement cannot
advance it. Missing or conflicting transitions remain visible for
reconciliation.

## Safety invariant

For a customs-controlled flow, an item may enter postal sorting or another
released route only when all of these are true:

1. its current transit is physically confirmed at the decision surface;
2. identity resolution is unambiguous for the relevant handling case;
3. registration and every policy-required evidence source, including EDI when
   required, are ready and sufficiently fresh;
4. an applicable attributed authority statement explicitly authorises release;
5. every referenced inspection prerequisite is satisfied;
6. no active restrictive statement or unresolved contradiction remains; and
7. the route uses a valid policy/package and receives positive physical
   confirmation.

Missing, stale, ambiguous, contradictory, unauthenticated, or uncorrelated data
never implies release. Passing DP2, accepting a command, timing out, or losing
network connectivity never substitutes for confirmation. Simulation evidence
is valid only inside its named run and can never satisfy a production release.

## Network availability

Each network package and operational configuration release has explicit
effective and expiry times. A disconnected centre continues current valid
flows and durably queues facts. After expiry it continues only flows explicitly
authorised for last-known-good operation; flows requiring fresh authority,
data, or configuration take a safe exception path. Loss of Core quorum prevents
new package publication but does not enter the local actuator path.

Inter-centre transfer is dispatch- and manifest-oriented, at-least-once,
idempotent, and ordered only within declared dispatch or journey scopes. Raw
centre databases and images are not replicated by default. Network envelopes
are source-authenticated, integrity- and replay-protected, and confidential in
transit; invalid envelopes never contribute business facts.

## Simulation and emulation

Simulation is a first-class non-production capability governed by the
[simulation and emulation baseline](simulation.md). It exercises the same
public ports and domain logic as real adapters; the Center Runtime never gains
a simulation-specific release, routing, or custody path.

Delivery is simulator first within each bounded slice: contracts and synthetic
profiles are fixed, required unavailable dependencies pass a standalone
simulator-ready gate, the real product consumer is implemented, and only then
is the integrated scenario accepted. This order does not permit simulators to
own product decisions or require future-slice emulators to be built early.

The physical simulation boundary is:

`Center Runtime → Modbus TCP → Conveyor Plant Simulator`

Slice 1 implements this boundary. `LineHandling.Runtime` contains the pure
line-state decisions and a bounded single-reader controller;
`LineHandling.Modbus` contains the cancellable TCP adapter; and
`CenterRuntime.Host` supplies validated configuration, resource lifetimes,
health, snapshots, and attributed evidence I/O. Neither product project
references simulator code. The canonical acceptance path is
`python3 scripts/run_slice.py --slice 1`; its local protocol composition is
executed directly with Podman Compose while retaining the reviewed
Docker-centre evidence-lane name.

The real Center Runtime remains the system under test and owns line-control
sequencing. Its adapter is the Modbus TCP client/master; the plant is the
server/slave and exposes only synthetic field I/O. The plant uses typed
topology and deterministic one-dimensional kinematics to model items,
segments, motors, drives, encoders, sensors, diverters, occupancy, jams, and
equipment-side safety state. Sensors and motors are entities inside the plant,
not containers or services. Required hard-wired safety is not replaced by
application logic.

X-ray is emulated as a byte/frame-level RS-232 or RS-485 device at its
acquisition, correlation, evidence-reference, timing, and fault interface. A
separate Matrix peer emulator exposes its application protocol over a plain
TCP byte stream; it is not Modbus. Public mappings and frames are deliberately
synthetic.

The bounded x-ray implementation includes standalone Go peers and probes,
plus product-side `Xray.Contracts`, the pure `Xray.Runtime` correlation core,
`Xray.Serial`, and `Xray.MatrixTcp`. Correlation state preserves station
acquisition, display, evidence, clear, Matrix evidence, and every Matrix
decision transition as separate facts. Product code references only its typed
contracts. Slice 4 Gate A absorbs the integrated orchestration obligation and
uses `SIM-014` and `SIM-015` as mandatory standalone prerequisites.

For the Slice 4 import line, one active Center Runtime owns one Modbus session
to the line/DP1/DP2 controller and one serial session to the x-ray controller.
The line mailbox alone mutates the immutable multi-transit aggregate. Serial
operation facts cannot move a transit: the upstream plant observation and
compatible handoff acceptance are both required to activate x-ray ownership,
and only the downstream plant observation returns it to the main line. The
integrated runtime rejects x-ray v1 and does not downgrade automatically.

PostgreSQL is the only Slice 4 runtime store. A dedicated advisory-lock
connection fences one line owner, a persistent owner epoch accompanies every
physical command, and aggregate revision plus owner epoch guard one atomic
snapshot/event/effect transition. EF storage entities map explicitly to
immutable domain snapshots; `xmin` remains only an additional storage
concurrency token. A dedicated migrator owns schema changes, and the host has
no database creation, migration, JSON, or in-memory fallback path.

Slice 5 extends that same owner-fenced line and PostgreSQL session with Postal
Sorting. `PostalSortingCoordinator` owns one bidirectional length-framed
Postal Equipment v1 session, but the line mailbox remains the sole line writer
and sole physical-effect claim authority. Recognition, exception reason,
controller progress, and physical outcome are separate state dimensions. The
irreversible point is the transaction that rechecks lease, revisions,
restriction, pinned plan, and topology; changes the route to
`DispatchAuthorized`; and claims exactly one Modbus v3 effect. A restriction
committed earlier prevents positive dispatch, while one committed later
appends `RetrievalRequired` without rewriting physical history.

Postal Equipment acceptance is never physical truth. The integrated plant v3
readback must match the complete case/route/effect/profile/epoch/sequence/port
tuple and the line-derived single occupant before a planned or exception route
is confirmed. The capacity-one controller remains occupied until a correlated
clear observation. Local sort plans are canonical, versioned deployment
inputs imported and revoked only by the database migrator; the host never
reads a plan file. `SQ-005` bulk exchange remains a future boundary.

The public emulator catalogue also covers independent control, postal
equipment, registration, EDI, customs/operator, and inter-centre peers.
Independent control simulation includes interception, manual-inspection
requirements, late retrieval, and a separate postal sort proposal. The
Network Core is never emulated: a scenario either runs real Core nodes or
omits Core behaviour and uses fixed reviewed inputs. Historical or vendor
protocol packs remain private and must conform to the public ports.

Every run starts from a bounded versioned scenario and writes an evidence
bundle with resolved inputs, model/build provenance, attributed timeline,
metrics, and invariant verdicts. Virtual time is the deterministic proof lane;
wall-clock runs are labelled as interactive, protocol, load, or operational
evidence. Every web-console action is recorded and exportable for headless
replay.

Configuration validation may run the same resolved scenario against an active
release and a candidate release to produce a deterministic behavioural diff.
That comparison reports changed requirements, routes, exceptions, blocked
cases, requested effects, and invariant outcomes. A candidate or shadow result
cannot become a production command or satisfy an authority requirement.

Execution has three profiles: fast in-process simulation, one-centre Docker
Compose integration, and multi-centre Kubernetes resilience/scale. A
simulation profile and its trust domain are explicitly non-production;
production startup rejects simulator endpoints and authority material.

## Deployment posture

Bounded concerns begin as modules in one Center Runtime. Conveyor sequencing
remains in its Line Handling module even when the Modbus TCP adapter is isolated
for fault containment. Hardware or other external-protocol adapters may also
run out of process when fault isolation requires it. The Network Core is a
separate odd-sized quorum of at least three nodes across failure domains. EDI
gateways and caches are logically separate capabilities even when co-located.

Docker Compose is the canonical local simulation integration platform.
Kubernetes is the canonical distributed simulation platform. Neither is a
domain dependency, and Kubernetes is not required for the fast deterministic
developer loop.

ADRs 0043 and 0045 select PostgreSQL with EF/Npgsql for Center Runtime state,
history, and local sort-plan deployment; they deliberately do not select full
event sourcing. ADR 0046 defines the cross-artifact configuration release and
execution-provenance semantics but does not select its datastore, signing
technology, authoring surface, or distribution protocol. No broker,
distributed consensus implementation, cloud, future microservice split, or
actor-per-item topology is selected by this baseline. Each still requires
measured evidence and a separate ADR.
