# Configuration-Driven Integration

Status: Accepted product and architecture concept (2026-08-15)

## Operational motivation

Experience across two national postal-automation programmes showed the same
delivery problem. Public postal and customs rules were only part of the system
definition. Each operator also had established internal flows, local exception
handling, installed equipment, historical decisions, and operating procedures
that an integration supplier could not unilaterally replace.

The difficult changes were therefore often not new device protocols. They were
small changes in the meaning of an external value, an evidence requirement, an
exception route, or the point at which an operator-owned workflow could
continue. Once such behaviour was embedded in application branches, changing
one flag could require a new development project, repeated negotiation, site
testing, and another commissioning window.

Commissioning, operator training, and maintenance exposed a second requirement:
configuration must be visible in execution. A stored value is not enough if an
operator or support engineer cannot see which approved rule used it, which
route it selected, and whether the equipment physically completed that route.

This repository retains only that sanitised lesson. It does not identify the
operators, sites, vendors, real codes, proprietary schemas, or historical
configurations from which the lesson was derived.

## Product thesis

Customs Postal Logistics is a governed, configuration-driven integration
platform for regulated postal operations. Stable product code defines what the
system can safely and truthfully do. Approved configuration defines how a
particular operator, jurisdiction, centre, and supported equipment installation
use those capabilities.

The objective is not to make every behaviour editable. It is to move legitimate
site and operator variation out of source-code forks while preserving:

- attributed legal and operational authority;
- deterministic decisions and replay;
- typed topology and bounded state machines;
- local autonomy during wide-area outages;
- explicit exception and reconciliation paths;
- command-to-confirmation separation; and
- physical and safety boundaries that configuration cannot override.

The same model serves both product lines. A retrofit release can bind approved
operator behaviour to an existing installation through vendor adapters. A new
centre can bind the same semantic behaviour to modular equipment without
changing the decision model.

## Configuration supply chain

Configuration is a controlled supply chain, not a mutable file read by a live
runtime.

```mermaid
flowchart LR
    S[Normative, operator, site and equipment inputs]
    A[Author and review typed artifacts]
    V[Validate, simulate and compare behaviour]
    P[Authenticate approval and publish]
    R[Immutable Operational Configuration Release]
    C[Autonomous Center Runtime]
    D[Deterministic decision and route intent]
    E[Equipment adapter and physical plant]
    F[Physical confirmation and execution audit]

    S --> A
    A --> V
    V --> P
    P --> R
    R -. verify, stage and activate locally .-> C
    C --> D
    D --> E
    E --> F
    C --> F
```

The first authoring path is engineering-managed, reviewed data packages. A
future operator-facing studio may provide visual editing, semantic diffs,
approval, and explanation, but it must produce the same artifacts and cannot
mutate runtime state directly.

## Artifact model

An `OperationalConfigurationRelease` is an immutable, data-only manifest. It
does not replace the existing configuration artifacts or combine them into one
unstructured document. It resolves an exact compatible set of them for a named
scope and activation interval.

| Artifact | Responsibility | Explicit non-responsibility |
|---|---|---|
| External contract mapping | Normalise supported external fields and codes into canonical observations or attributed statements while retaining contract and source provenance | Cannot turn an unauthenticated source or arbitrary value into authority |
| Operator policy pack | Express approved, jurisdiction- and date-scoped evidence requirements, decision tables, exception policies, and allowed business outcomes | Cannot bypass restrictive dominance, physical truth, or safety invariants |
| `CenterProfile` | Select reviewed capabilities, typed topology, adapters, mappings, safe destinations, and bounded site values | Cannot introduce executable node kinds, states, effects, protocols, or scripts |
| Local operating or routing plan | Map logical destinations and recognised routing information to reviewed local equipment and bounded operating policy | Cannot make controller acceptance a physical outcome or select an unreviewed port |
| Network package | Publish approved network registry, trust, schema, route, and dispatch constraints | Cannot issue a live item command or create customs or interception authority |
| `OperationalConfigurationRelease` | Pin exact artifact keys, versions, digests, scope, compatibility, approvals, validity, and offline rules for local activation | Cannot hide conflicts through runtime precedence or deep merging |

Real proprietary mappings and production packages remain outside the public
repository. Public fixtures may demonstrate only synthetic contracts and
values.

## Scope without override inheritance

Normative constraints, operator policy, centre capability, local plans, and
live item facts have different owners. They are not a cascade in which the most
specific value silently wins.

- normative and attributed authority sources define what may authorise or
  restrict an outcome;
- operator policy defines approved requirements and choices within that
  authority model;
- a centre profile proves what the installation can execute and where its safe
  exits are;
- a local plan binds permitted logical outcomes to reviewed equipment; and
- live facts determine which approved rule is applicable to the current case.

The release must resolve all required references before activation. An overlap,
contradiction, unknown value, unsupported capability, missing safe route, or
ambiguous ownership is a validation failure. The runtime does not repair it by
guessing a precedence order.

## Semantic normalisation

External flags and codes are boundary data, not domain behaviour. A supported
mapping may normalise a synthetic external value into a typed fact such as a
manual-inspection requirement, but it retains the raw evidence reference,
source identity, contract version, mapping version, and effective time.

Policy evaluates the typed fact. Routing then selects a logical destination.
The centre profile and local plan bind that destination to supported equipment.
An adapter translates the resulting semantic intent into a vendor protocol.
Command request, adapter acceptance, actuator action, and physical confirmation
remain separate facts throughout this chain.

This separation allows a field mapping, an operator decision rule, a local
route, and a device binding to evolve independently without concealing which
change affected execution.

## What configuration may change

Within schemas and bounds defined by product code, approved configuration may
change:

- mappings for supported external contract variants;
- evidence requirements, freshness limits, and named exception outcomes;
- typed decision tables and parameters of reviewed workflow primitives;
- logical routes and mappings to reviewed centre destinations;
- supported equipment selections from a code-defined capability vocabulary;
- bounded retry, timeout, refeed, escalation, and offline policies; and
- activation, expiry, and last-known-good permissions.

## What remains code and authority

Configuration cannot:

- create customs, independent-control, or physical authority;
- alter restrictive-dominant composition or make missing data imply release;
- replace certified machine controls, hard-wired interlocks, or emergency stop;
- redefine physical confirmation or rewrite a completed physical outcome;
- invent a topology node, lifecycle state, domain effect, or protocol semantic;
- execute arbitrary expressions, scripts, plugins, or database mutations;
- weaken production isolation from simulators or synthetic trust material; or
- erase provenance, approval, revocation, or execution history.

A new semantic capability still requires code, tests, and an ADR. The accepted
boundary deliberately rejects a general-purpose workflow engine.

## Proportionate change classes

Governance is strict but not identical for every change. The approval policy
selects gates from the artifact owner, scope, and operational risk:

| Change class | Minimum concern |
|---|---|
| Supported external mapping | Contract conformance, source provenance, semantic diff, and approval by the mapping owner |
| Operator evidence or routing policy | Business ownership, effective interval, deterministic behavioural diff, and safe-absence review |
| Centre plan or equipment binding | Topology and capability conformance, scenario proof, site engineering approval, and commissioning evidence where required |
| Physical-control timing or equipment limit | Only a bounded reviewed value when explicitly allowed by the equipment contract; otherwise it is an engineering and safety change |
| New state, effect, protocol, authority, or safety meaning | Product code, tests, safety review where applicable, and a new ADR rather than configuration |

This reduces unnecessary software release work for bounded policy changes
without allowing a low-risk label to waive the universal authority, audit, or
safety invariants.

## Change lifecycle

### Author and validate

A candidate artifact has an owner, schema version, immutable key and version,
canonical digest, scope, effective interval, provenance, and required approval
metadata. Validation covers schema and canonical form as well as semantic
properties:

- every reference resolves to an exact version and digest;
- required policy and capability inputs are complete;
- intervals and scopes do not overlap ambiguously;
- topology remains bounded and every applicable flow reaches a safe exit;
- every logical destination has a supported local binding;
- adapter and contract versions are compatible; and
- the release contains no executable payload or private deployment material.

### Simulate and compare

The candidate is executed against deterministic synthetic scenarios and, where
permitted, sanitised replay inputs. The result is compared with the active
release as a behavioural diff. It identifies changed requirements, routes,
exceptions, blocked cases, physical intents, and invariant results rather than
showing only text changes.

A staged candidate may also run in non-actuating shadow evaluation. Shadow
output is a proposal and evidence source only. It cannot command equipment or
satisfy authority or physical-confirmation requirements.

### Approve and publish

Production publication requires authenticated approval under a versioned
governance policy. The publication channel records the exact manifest, signer
or approver identities, approval policy, time, and integrity material. Storing
or distributing a release does not itself grant customs or item-control
authority.

### Stage and activate

A centre verifies the release independently, confirms that every referenced
artifact is present and compatible, and stages it before the effective time.
Activation is local and atomic for the resolved release; a centre never runs a
partially updated set by silently mixing old and new dependencies.

The active release is not a synchronous wide-area dependency. Expiry,
last-known-good operation, and safe absence follow the autonomous-centre rules.
If no complete applicable release is locally verified, the affected positive
flow is not ready and uses its reviewed safe path.

### Pin and execute

Activation does not mutate cases already in progress. A decision pins the
release and the exact artifact versions it used at its named control episode or
route intent. Before an irreversible positive physical effect, the Center
Runtime revalidates the relevant release, policy, plan, topology, owner fence,
and active restrictions in the same protected decision boundary.

A later valid restrictive statement starts a new control or retrieval episode.
Emergency revocation prevents new positive effects covered by the revoked
artifact and sends unresolved work to a safe exception or reconciliation path;
it does not rewrite earlier decisions or report a completed movement undone.

### Replace, revoke, and recover

History is append-only. Correction or rollback is a new release that references
previously validated, still-permitted artifacts or new corrected versions. A
revoked artifact is never made active again by relabelling it. Recovery records
which release and effects were committed before a failure and resumes only from
durable, correlated facts.

## Execution explanation

Every material decision records:

- release identity, version, digest, scope, and effective time;
- exact mapping, policy, profile, plan, topology, and contract versions used;
- applicable rule identifiers and attributed input facts;
- the selected requirement, logical route, or exception;
- requested effect and adapter/profile provenance; and
- later acceptance, action, confirmation, or reconciliation facts.

This retained chain must answer why a case followed a route, which approved
change produced that behaviour, and whether the physical result matched the
decision. It also permits the historical input to be replayed against both its
original release and a candidate release without consulting ambient latest
configuration.

## Product surface and measures

The long-term operator surface is more than a configuration editor. It includes
artifact ownership, semantic diff, scenario selection, behavioural comparison,
approval, staged rollout, shadow results, activation status, revocation, and
case-level explanation.

Useful product measures include:

- lead time from an approved policy change to a validated release;
- proportion of operator and site changes delivered without runtime code;
- behavioural differences found before activation;
- number of location-specific source forks, with zero as the target;
- failed or revoked releases and recovery time; and
- completeness of decision-to-physical-confirmation provenance.

## Current implementation boundary

This is an accepted design direction, not a claim that the complete
configuration platform exists. The repository currently implements only
bounded parts of the model, including validated synthetic centre profiles,
code-defined topology, deterministic scenarios, evidence bundles, and local
sort-plan import, pinning, revocation, and dispatch-time revalidation.

Authoring tools, a configuration studio, general package distribution,
cross-artifact release activation, behavioural-diff reporting, and production
operator packages remain future implementation work. They require explicit
delivery backlogs and technology selections before executable claims expand.

## Governing decisions

This concept is governed by:

- [ADR 0008](adrs/0008-keep-decision-logic-pure.md) for deterministic decision
  inputs and retained versions;
- [ADR 0009](adrs/0009-classify-evidence-and-rule-provenance.md) for source and
  rule authority;
- [ADR 0010](adrs/0010-load-versioned-destination-policy.md) for immutable
  policy packs;
- [ADR 0019](adrs/0019-use-typed-topology-and-state-machines.md) for bounded
  configuration vocabulary;
- [ADR 0028](adrs/0028-run-autonomous-center-runtimes.md) for local autonomy and
  centre profiles;
- [ADR 0031](adrs/0031-use-a-distributed-network-coordination-core.md) for
  governed network publication without item authority;
- [ADR 0036](adrs/0036-use-deterministic-scenarios-and-evidence-bundles.md) for
  replay and proof artifacts;
- [ADR 0045](adrs/0045-deploy-local-sort-plans-through-the-migrator.md) for the
  first implemented local plan lifecycle; and
- [ADR 0046](adrs/0046-govern-configuration-as-versioned-operational-releases.md)
  for the cross-artifact release and change lifecycle.
