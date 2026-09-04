# ADR 0046: Govern Configuration As Versioned Operational Releases

Status: Accepted (2026-08-15)

## Context

Postal operators combine public and international obligations with established
internal procedures, local exception flows, installed equipment, and
site-specific operating constraints. Operational experience across more than
one national automation programme showed that small semantic changes could
become long software change requests when external values, workflow choices,
and physical routes were embedded directly in application branches.

The accepted architecture already has versioned policy packs, typed centre
profiles, approved network packages, deterministic scenarios, and locally
deployed sort plans. Those mechanisms need one governed cross-artifact change
model. A mutable configuration file, silent override hierarchy, or
general-purpose workflow engine would weaken replay, site consistency,
authority boundaries, and physical safety.

## Decision

Configuration is delivered as immutable, typed artifacts assembled into a
versioned `OperationalConfigurationRelease`. The release is a data-only
manifest, not one unstructured configuration blob. It identifies its release
key and version, schema, operator/jurisdiction/centre scope, effective and
expiry times, exact artifact keys and canonical digests, compatibility
constraints, approval-policy version, canonical manifest digest, authenticated
approval envelope, and explicit offline or last-known-good permissions.

The referenced artifacts retain separate ownership:

- supported external-contract mappings normalise boundary values and retain
  source and mapping provenance;
- approved operator policy packs express scoped requirements, typed decision
  tables, and exception policy;
- `CenterProfile` selects code-defined capabilities, topology, adapters,
  mappings, safe destinations, and bounded site values;
- local operating and routing plans bind permitted logical outcomes to reviewed
  local equipment; and
- network packages constrain registry, trust, schema, route, and dispatch
  capabilities without selecting live item actions.

These scopes do not form a runtime "most specific wins" inheritance chain. A
release resolves every required reference before activation. Missing,
overlapping, contradictory, ambiguous, unsupported, or incompatible inputs
reject the release or make the affected positive flow unready; the runtime does
not guess a precedence order.

The initial authoring model is engineer-managed reviewed data packages. Before
production publication, a candidate passes canonical/schema validation,
semantic and provenance checks, topology and capability conformance, adapter
compatibility, deterministic scenarios, and a behavioural comparison with the
active release. A candidate may run in non-actuating shadow evaluation, but its
output is non-authoritative and cannot command equipment.

The versioned governance policy selects proportionate approval and evidence
gates from artifact ownership, scope, and operational risk. A supported mapping
change, operator policy change, centre routing change, and physical-control
change do not automatically share one workflow. Risk classification cannot
waive authority, provenance, safe-absence, physical-confirmation, production-
isolation, or equipment-safety invariants. A value that affects certified or
hard real-time equipment behaviour is configurable only when a reviewed
equipment contract supplies a validated safe range; otherwise it remains an
engineering and safety change.

Publication requires authenticated approval under a versioned governance
policy. The publication and local deployment histories are append-only. A
centre independently verifies and stages the complete release, then activates
it locally and atomically at its effective time. The Center Runtime never
synchronously depends on the publication channel for an item or actuator
decision. Distribution may use the Network Coordination Core for its accepted
scope or a local deployment capability for centre-owned artifacts; this ADR
does not select their implementation technology.

Every material decision retains the active release identity and digest, the
exact mapping, policy, profile, plan, topology, and contract versions actually
used, applicable rule identifiers, effective time, and attributed input facts.
Requested effects retain that provenance through adapter acceptance, actuator
action, physical confirmation, exception, or reconciliation. Replay uses these
pinned inputs rather than ambient latest configuration.

Release activation does not mutate work already in progress. A case pins its
applicable configuration at a named control episode or route intent. Before an
irreversible positive physical effect, the Center Runtime revalidates the
relevant release and artifact status, effective interval, topology, plan,
owner fence, and active restrictions within the protected decision boundary.
A later valid restrictive statement starts a new control or retrieval episode
under the accepted restrictive-dominant rules.

Emergency revocation prevents new positive effects covered by the revoked
artifact and moves unresolved work to its reviewed safe exception or
reconciliation path. It does not rewrite a prior decision or reverse a
completed physical fact. Replacement or rollback is published as a new
release. A revoked artifact cannot be reactivated merely by referencing or
renaming it.

Configuration may use typed decision tables and parameters of code-defined
workflow primitives. It cannot contain arbitrary expressions, executable
scripts, downloadable plugins, direct database mutations, or new topology node,
lifecycle state, effect, authority, or protocol kinds. Adding any such semantic
capability requires product code, tests, and a later ADR. This decision extends
ADR 0019 and does not supersede its rejection of a general-purpose workflow
engine.

Configuration cannot create customs, independent-control, or physical
authority; alter restrictive-dominant composition; make missing or ambiguous
data imply release; redefine physical confirmation; bypass equipment safety;
or weaken production isolation from simulators. A future visual configuration
studio must produce the same reviewed artifacts and cannot be a privileged
runtime state editor.

This decision extends ADRs 0008, 0009, 0010, 0019, 0028, 0031, 0036, and 0045.
It defines lifecycle and execution semantics but does not select a serialization
format, configuration datastore, signing technology, authoring UI, distribution
protocol, or implementation slice. Those choices require measured evidence and
separate implementation decisions.

## Consequences

Operator and site variation can evolve without location-specific source forks
when it stays inside the reviewed semantic vocabulary. Each change remains
attributed, comparable, replayable, locally deployable, and visible in actual
execution.

The product must maintain canonical artifacts, cross-artifact validation,
behavioural diff, approval and revocation records, atomic local activation,
offline rules, case-level pinning, and explanation data. This is more work than
loading a configuration file, but it prevents configuration from becoming
unreviewed application code.

Some changes still require code. New device semantics, workflow primitives,
authority types, topology kinds, or safety behaviour remain normal product
development rather than configuration customization.

## Verification

Future implementation evidence must prove:

- canonicalization, checksums, immutable keys, approval integrity, scope, and
  effective-interval validation;
- rejection of missing, conflicting, overlapping, executable, unsupported, or
  ambiguously owned inputs;
- deterministic active-versus-candidate behavioural comparison over identical
  resolved scenarios;
- non-actuating and non-authoritative shadow evaluation;
- complete local verification and atomic activation without mixed artifact
  versions;
- valid, expired, revoked, offline, and last-known-good centre behaviour;
- configuration pinning, dispatch-time revalidation, crash recovery, replay,
  and case-level execution explanation; and
- preservation of authority, restrictive dominance, physical confirmation,
  hardware-safety, and production-isolation invariants.

Until those gates are implemented, this ADR is an accepted design constraint
and not a claim that the complete configuration platform exists.
