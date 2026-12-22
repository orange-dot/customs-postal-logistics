# Architecture ADR Closure

Date: 2026-08-15

This register closes every decision inherited from the frozen predecessor and
the multi-centre, simulation, and governed-configuration decisions made for
the successor. The
predecessor remains historical evidence and is not edited. The successor keeps
inherited numbers so proposal, review finding, and final decision can be traced
without copying the old documents.

`Rewritten` means that the useful intent survived but the final decision is the
successor ADR, not the original proposal text. `Replaced` means the proposal as
written was rejected and a different decision now occupies that number.

## Proposal disposition

| Source | Disposition | Successor decision | Closure reason |
|---|---|---|---|
| 0001 | Adopted | [ADR 0001](adrs/0001-record-architecture-decisions.md) | ADR discipline remains the governance baseline. |
| 0002 | Rewritten | [ADR 0002](adrs/0002-organize-by-bounded-concern.md) | Keeps functional core and file discipline; adds explicit bounded concerns and dependency rules. |
| 0003 | Adopted with guard | [ADR 0003](adrs/0003-use-pinned-net-11-preview.md) | Preview is accepted for the greenfield main branch, but production support requires a later release gate. |
| 0004 | Replaced | [ADR 0004](adrs/0004-serialize-line-state-and-use-structured-concurrency.md) | Cancellation survives; actor-per-item and framework-driven topology do not. |
| 0005 | Rewritten | [ADR 0005](adrs/0005-use-unions-for-closed-domain-alternatives.md) | Adds explicit null handling and prohibits discard arms that defeat exhaustiveness. |
| 0006 | Adopted | [ADR 0006](adrs/0006-use-operation-specific-outcomes.md) | Operation-specific outcomes remain clearer than a universal result wrapper. |
| 0007 | Rewritten | [ADR 0007](adrs/0007-parse-external-data-into-typed-values.md) | Adds an exception path for physically present but unparseable items. |
| 0008 | Rewritten | [ADR 0008](adrs/0008-keep-decision-logic-pure.md) | Adds enforceable analyzer and reference boundaries. |
| 0009 | Rewritten | [ADR 0009](adrs/0009-classify-evidence-and-rule-provenance.md) | Real operational evidence is allowed, but legacy behaviour is not promoted to policy by default. |
| 0010 | Rewritten | [ADR 0010](adrs/0010-load-versioned-destination-policy.md) | Rules are destination-, jurisdiction-, and date-scoped capability packs. |
| 0011 | Adopted | [ADR 0011](adrs/0011-keep-classification-advisory.md) | Classification remains a human-authorised workflow with evidence. |
| 0012 | Adopted | [ADR 0012](adrs/0012-use-date-effective-sdr-rates.md) | Date-effective conversion remains a port and missing rates fail closed. |
| 0013 | Rewritten | [ADR 0013](adrs/0013-isolate-versioned-external-contracts.md) | Adds contract variants, attribution, idempotency, and truthful delivery ledgers. |
| 0014 | Adopted with guard | [ADR 0014](adrs/0014-model-fiscal-and-sanctions-capability-seams.md) | The seams exist; absent required policy prevents release rather than inventing rules. |
| 0015 | Rewritten | [ADR 0015](adrs/0015-model-customs-decisions-asynchronously.md) | The conveyor never waits for a remote decision; late decisions have explicit regimes. |
| 0016 | Rewritten | [ADR 0016](adrs/0016-model-the-integrated-physical-line.md) | Each centre is one integrated physical installation, and line-wide state gets one owner. |
| 0017 | Rewritten | [ADR 0017](adrs/0017-separate-screening-requirement-and-disposition.md) | Screening escalation and legal disposition are separate models; all routes are explicit. |
| 0018 | Rewritten | [ADR 0018](adrs/0018-treat-government-feed-as-optional-capability.md) | Keeps an optional evidence/escalation capability without publishing or hard-coding a restricted protocol. |
| 0019 | Replaced | [ADR 0019](adrs/0019-use-typed-topology-and-state-machines.md) | A linear stage list cannot faithfully represent branches, refeed, and separate customs lifecycle state. |
| 0020 | Rewritten | [ADR 0020](adrs/0020-make-dp1-an-exhaustive-gate.md) | Corrects the decision table, removes wildcard matches, and makes refeed policy bounded and source-owned. |
| 0021 | Rewritten | [ADR 0021](adrs/0021-make-dp2-a-set-valued-release-boundary.md) | Adds jurisdiction, line occupancy ownership, and set-valued diversion confirmation. |
| 0022 | Rewritten | [ADR 0022](adrs/0022-correlate-conveyor-xray-and-customs-channels.md) | Treats x-ray as an integrated station with an isolated adapter and explicit multi-channel correlation. |
| 0023 | Replaced | [ADR 0023](adrs/0023-separate-postal-and-handling-identities.md) | S10 is not the only identifier and a barcode is not a safe global stream key. |
| 0024 | Rewritten | [ADR 0024](adrs/0024-model-outward-exceptions-as-non-import-routes.md) | Adds outward destinations to the shared route model and keeps damage as a separate fact. |

No inherited proposal remains `Proposed` in the successor.

## Successor expansion decisions

The following decisions incorporate the additional operational evidence and
the multi-centre, simulation, and governed-configuration product directions.
They are new successor decisions rather than copied predecessor ADRs.

| Decision | Status | Scope and precedence |
|---|---|---|
| [ADR 0025](adrs/0025-bring-postal-sorting-into-the-product-boundary.md) | Accepted | Brings postal identification and sorting into the product, supports generic import/domestic/inter-centre ingress with import first, extends ADRs 0002 and 0016, and supersedes the external/downstream-sorter wording in ADRs 0019 and 0024 without changing their other rules. |
| [ADR 0026](adrs/0026-compose-independent-control-statements.md) | Accepted | Preserves independent source statements, makes active restrictions dominate positive decisions, and gives manual inspection explicit requirement-scoped resolution semantics. |
| [ADR 0027](adrs/0027-use-position-aware-interception-and-retrieval.md) | Accepted | Defines pre-DP2 interception, DP2 control, same-centre post-DP2 retrieval, and inter-centre retrieval; supersedes only ADR 0015's incident-only treatment after confirmed release. |
| [ADR 0028](adrs/0028-run-autonomous-center-runtimes.md) | Accepted | Uses one codebase and validated centre profiles, keeps all real-time physical authority local, and defines bounded last-known-good operation after plan expiry. |
| [ADR 0029](adrs/0029-exchange-inter-center-data-around-dispatch-manifests.md) | Accepted | Uses durable, at-least-once, idempotent, dispatch-oriented exchange with source-owned facts and item-level exceptions. |
| [ADR 0030](adrs/0030-model-network-journeys-visits-dispatches-and-custody.md) | Accepted | Extends ADR 0023 with network journeys, centre visits, control episodes, dispatches, and confirmed sender/in-transit/receiver custody transitions. |
| [ADR 0031](adrs/0031-use-a-distributed-network-coordination-core.md) | Accepted | Establishes a logically central, physically distributed control plane that cannot originate item-level hold/intercept decisions or physical facts. |
| [ADR 0032](adrs/0032-model-edi-as-versioned-multi-source-enrichment.md) | Accepted | Separates EDI enrichment from authority and inter-centre transport, preserves field provenance, and distinguishes absence, ambiguity, conflict, unavailability, and invalid response. |
| [ADR 0033](adrs/0033-make-simulation-and-emulation-first-class-capabilities.md) | Accepted | Makes simulation a maintained public capability over production ports, with explicit run provenance and a hard production boundary. |
| [ADR 0034](adrs/0034-model-the-conveyor-behind-a-controller-emulator.md) | Accepted; partially superseded | Its deterministic plant, topology, clock, physical entities, faults, and invariants remain; ADR 0038 replaces the separate controller emulator and its ownership of line control. |
| [ADR 0035](adrs/0035-emulate-equipment-and-authorities-through-public-contracts.md) | Accepted; partially superseded | Its equipment, authority, data, and exchange-peer emulators remain; ADR 0038 removes the Network Control-Plane Simulator. |
| [ADR 0036](adrs/0036-use-deterministic-scenarios-and-evidence-bundles.md) | Accepted | Makes scenarios bounded and replayable, records interactive actions, separates virtual/wall-clock evidence, and requires a complete run bundle. |
| [ADR 0037](adrs/0037-use-layered-container-simulation-profiles.md) | Accepted; partially superseded | Its three profiles and container rules remain; ADR 0038 removes the controller and network-package simulators from the Docker centre profile. |
| [ADR 0038](adrs/0038-keep-core-and-center-control-in-the-system-under-test.md) | Accepted | Keeps the real Core and Center Runtime as systems under test, assigns line control to the Center Runtime, and limits conveyor simulation to a Modbus TCP physical plant. |
| [ADR 0039](adrs/0039-use-modbus-tcp-raw-tcp-and-serial-equipment-boundaries.md) | Accepted | Selects Modbus TCP for conveyor field I/O, plain/raw TCP for Matrix integration, and byte/frame-level RS-232 or RS-485 for x-ray equipment. |
| [ADR 0040](adrs/0040-build-delivery-slices-simulator-first.md) | Accepted | Requires contract-ready and standalone simulator-ready gates before product consumer implementation, followed by real-product integration and complete evidence. |
| [ADR 0041](adrs/0041-use-go-for-non-production-simulators.md) | Accepted | Allows pinned Go only for non-production simulator peers and tools while product code and public contracts remain on .NET. |
| [ADR 0042](adrs/0042-coordinate-main-line-and-xray-ownership.md) | Accepted | Coordinates the main conveyor and x-ray black box through fenced Modbus/serial ownership while keeping controller operations separate from physical position truth. |
| [ADR 0043](adrs/0043-use-postgresql-transactional-runtime-state.md) | Accepted | Selects PostgreSQL state-plus-history storage, transactional transitions, advisory lease and fencing, inbox/outbox, and explicit physical-effect recovery for Slice 4. |
| [ADR 0044](adrs/0044-correlate-postal-controller-and-plant-handoff.md) | Accepted | Separates postal recognition, controller progress, and physical truth; linearizes restriction races in the line mailbox; and correlates Postal TCP operations with Modbus v3 readback. |
| [ADR 0045](adrs/0045-deploy-local-sort-plans-through-the-migrator.md) | Accepted | Makes canonical local sort plans append-only PostgreSQL deployment inputs with pinned provenance and dispatch-time revalidation, while leaving SQ-005 exchange out of scope. |
| [ADR 0046](adrs/0046-govern-configuration-as-versioned-operational-releases.md) | Accepted | Governs operator, jurisdiction, centre, and equipment variation as typed artifacts resolved into immutable operational releases with validation, behavioural comparison, approval, local activation, pinning, revocation, and execution provenance. It extends the existing bounded vocabulary and does not introduce a general-purpose workflow engine. |
| [ADR 0047](adrs/0047-use-supported-net-11-release.md) | Accepted | Replaces ADR 0003's preview SDK and language selection with the supported .NET 11 release, and sets the rule for servicing updates and patched Alpine packages. |

All ADRs from 0001 through 0047 are closed and accepted. The partial
supersessions above leave every other clause of ADRs 0003, 0015, 0019, 0024, 0034,
0035, and 0037 in force.

## Review finding resolution

| Finding | Resolution |
|---|---|
| A1 | ADR 0020 defines every assessment case and every nullable lookup combination; wildcard arms are forbidden. |
| A2 | ADR 0005 requires explicit union cases plus explicit `null`; `_` and `default` are forbidden for domain unions. |
| A3 | ADR 0017 defines `XrayOnly` and `RemoteInspection` as baseline requirements; manual inspection is an escalation. |
| A4 | ADR 0017 removes `Rejected` from the screening lattice and models it as a legal disposition with a safe physical route. |
| A5 | ADR 0021 defines the DP2 command/confirmation contract; undefined outcome and lookup types are removed. |
| A6 | ADR 0023 uses a local handling case and transit identity, not a guessed retention window, to separate histories. |
| A7 | ADR 0006 prohibits a generic result wrapper at domain boundaries, including identifier parsing. |
| A8 | ADRs 0016 and 0024 include outward/export destinations in the shared destination vocabulary. |
| A9 | The ADR index is dependency ordered; concurrency and actor topology are no longer coupled. |
| B1 | The successor starts with new paths and modules; no predecessor code-path inventory is copied. |
| B2 | No historical test-count claim is repeated. Verification counts must come from the current commit. |
| B3 | Source and disclaimer claims live in this repository's evidence boundary, not in a different document. |
| B4 | The index titles match the accepted files. A consistency check verifies this before handoff. |
| B5 | Architecture questions are closed here. Unavailable production policy is an explicit capability gate, not an implicit guess. |
| B6 | No CI job count is claimed before CI exists. |
| G1 | Jurisdiction is mandatory on a release authorisation and rule evaluation. |
| G2 | ADRs 0004 and 0016 assign mutable predictive tracking and surface occupancy to one line-state owner. |
| G3 | ADR 0021 models a diverter confirmation as a set of affected transits and records collateral diversion separately. |
| G4 | ADR 0008 requires reference-direction tests plus analyzer/IL enforcement of the pure core boundary. |
| G5 | ADR 0004 rejects an actor framework as a baseline and retains cancellation, backpressure, and measured concurrency. |

## Deliberately deferred inputs

The architecture is closed even though production deployments still need
operator-owned data. A missing input has an accepted safe behaviour:

- no approved refeed policy: automated refeed is disabled;
- no destination or jurisdiction policy pack: the affected item cannot be
  released automatically;
- no current conversion rate: value-dependent clearance remains unresolved;
- no government-feed capability: no connection is attempted, and any policy
  that requires it prevents automatic release;
- no published, unexpired local sort plan or recognised destination: the item
  takes the reviewed centre-profile exception port; controller absence or
  acceptance never becomes a route confirmation;
- no complete, compatible, approved, and locally verified operational
  configuration release: the affected positive flow is not ready and takes
  its reviewed safe exception path rather than mixing artifact versions;
- a candidate or shadow configuration result: it may contribute comparison
  evidence only and can never command equipment or satisfy authority or
  physical-confirmation requirements;
- no current, unambiguous EDI enrichment when policy requires it: automatic
  release is prohibited and the item takes data resolution or another safe
  exception path;
- no Network Core quorum: no new control-plane package is published, while
  centres use their locally verified package under its validity rules;
- no configured or currently trusted package-approval authority: no new
  control-plane package can be published;
- expired network package: only explicitly permitted last-known-good flows
  continue; every flow requiring fresh authority or data takes its safe path;
- no inter-centre connectivity: facts remain in the durable outbox, and
  physical dispatch occurs offline only when the active package permits it;
- no receiving-centre confirmation after departure: custody remains
  `InTransitCustody` and reconciliation stays open;
- no confirmed location for retrieval: the request remains unresolved and is
  escalated with its last known custody rather than being reported as complete;
- no running Core in a scenario: the scenario may use a reviewed synthetic
  package fixture, but it cannot claim Core publication, quorum, analytics, or
  recovery evidence and no Core emulator is substituted;
- no executable simulation runner: the simulation baseline remains a design
  contract and no scenario may be reported as executed or passing;
- no complete simulation manifest, resolved inputs, timeline, and invariant
  verdict: the run is exploratory and cannot be cited as passed proof;
- no optional private protocol pack: public generic emulation remains
  available, but exact historical/vendor compatibility is not claimed; and
- a production profile that references a simulator endpoint, trust root, or
  simulation-control API: startup fails rather than substituting simulated
  evidence.

The concrete Core datastore, consensus library, message transport, EDI gateway
placement, future centre microservice split, simulation engine implementation,
Modbus library, virtual serial mechanism, web framework, container packaging,
Kubernetes packaging, fault-injection tool, configuration artifact formats,
configuration datastore, signing technology, authoring surface, and
distribution protocol remain implementation selections. Their required
authority, availability, consistency, safety, replay, transport, and evidence
semantics are already closed by the ADRs above; choosing products requires
measured prototypes and later ADRs.
