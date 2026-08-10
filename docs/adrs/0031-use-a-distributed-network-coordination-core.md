# ADR 0031: Use A Distributed Network Coordination Core

Status: Accepted (2026-08-10)

## Context

A many-centre system needs a common registry, network plans, trust and contract
versions, cross-centre reconciliation, and aggregate analysis. A single central
server would be a failure domain, but putting every centre and actuator into
one consensus system would make local operation depend on the wide-area
network.

Central analysis is useful, yet it must not silently become a new customs or
independent-control authority. In particular, the network operator must not be
able to manufacture an item-level hold or interception merely from an analytic
finding.

## Decision

Introduce a logically central and physically distributed `Network Coordination
Core`. Its authoritative control-plane scope is limited to:

- centre identity, capability, and endpoint registry;
- supported contract, schema, and trust versions;
- approved network route and dispatch plans, expressed as versioned rules and
  permitted destination capabilities rather than live item commands; and
- the committed version, validity, and publication history of those packages.

A package is published only after authenticated approval under versioned
governance policy. The Core does not derive customs authority from the fact
that it stores or publishes configuration. Packages are integrity-protected
and independently verifiable by a disconnected centre before they become
active.

The Core is never authoritative for a centre's sensor observations, physical
position, actuator command, physical confirmation, or custody event. It cannot
originate `NetworkOperationalHold`, `NetworkIntercept`, or any equivalent
item-level operational directive. Customs and independent control sources
remain authoritative for their own signed statements. The Core may validate,
relay, deduplicate, and retain such a statement unchanged, but cannot alter its
scope, priority, validity, or outcome.

The Center Runtime evaluates a network plan against local evidence and maps a
permitted logical destination through its own centre sort plan. The Core cannot
select a live item's physical cell, diverter, or actuation time.

The control plane runs as an odd-sized quorum of at least three nodes across
independent failure domains. Strong consensus is used only to publish a new
control-plane version. Without quorum, no new plan, trust set, schema set, or
registry mutation is committed. Centres continue according to ADR 0028 using
their locally verified package and its explicit validity/fallback rules.

Centre facts are federated rather than globally transacted. The Core builds
eventually consistent journey, dispatch, custody, reconciliation, and metric
projections from source-attributed events. Sender and receiver authority remains
as defined in ADRs 0029 and 0030. No actuator waits for a Core projection or
consensus round.

Network analytics may produce a finding, forecast, anomaly, or proposed policy
change. Such output is non-authoritative until the appropriate human or
external authority approves a versioned network package or issues its own
attributed source statement. Analytics cannot be converted directly into an
item command.

This ADR selects consistency and authority semantics, not a database, broker,
consensus library, cloud, or deployment vendor. Technology selection requires
measured prototypes and a separate ADR.

## Consequences

The network has one governed control-plane view without a single-node failure
or wide-area dependency in local control. Quorum loss stops change rather than
centre operation. Global operational views are delayed and may show explicit
disagreement until source facts reconcile.

## Verification

Failure tests remove Core nodes, quorum, and all centre connectivity while
centre simulations continue under valid and permitted last-known-good plans.
Authorization tests prove that the Core API has no path to create an item-level
hold, intercept, customs statement, actuator command, or physical
confirmation. Projection tests preserve conflicting source facts and identify
their owners.
