# ADR 0025: Bring Postal Sorting Into The Product Boundary

Status: Accepted (2026-08-10)

## Context

The initial baseline represented onward sorting as a terminal adapter outside
the product. Operational evidence shows a tighter system boundary: customs and
postal processing share one automated centre, and a released import item may
continue directly into internal identification and sorting on the same wider
material-handling system. The same product also needs to serve many centres
without creating location-specific forks.

Sorting is not customs authority, but treating its observations, route plans,
and confirmations as an opaque external handoff would hide physical state that
the centre must reconcile. An independent control integration may also provide
both an interception statement and postal-routing information; those roles
must remain distinct even when one external capability supplies both.

## Decision

`Postal Sorting` is an internal bounded concern of the centre product. Its
domain model supports import, domestic, and inter-centre ingress. The first
implementation slice serves released import traffic; the wider vocabulary is
defined now so later ingress paths do not require a competing sorting model.

Postal Sorting owns:

- scanner, image, and recognition observations used for postal routing;
- versioned centre sort plans and positive route proposals;
- no-read, ambiguity, and timeout outcomes;
- translation from a selected logical sort destination to a controller port;
- requested commands, controller acceptance, physical confirmation, and
  reconciliation; and
- sorting audit and retention policy.

Its lifecycle includes at least `AwaitingObservation`, `ImageAvailable`,
`RecognitionPending`, `Recognized`, `NoRead`, `TimedOut`, `RouteCommanded`,
`RouteConfirmed`, and `Exception`. A controller accepting a command is not
evidence that the item physically took that route.

The code-defined physical topology may contain typed postal-sorting stations,
cells, and exception destinations. A centre profile selects supported nodes,
edges, and adapters from that reviewed vocabulary. Equipment protocols,
addresses, and proprietary recognition schemas stay in versioned adapters.
Network plans may constrain the permitted destination centre or service, but
the local sort plan maps that logical destination to local equipment and the
Center Runtime selects the live item route.

`Independent Control Integration` is a separate bounded concern. It records
attributed control statements and, where the supported contract provides one,
separate postal sort proposals. A sort proposal carries no customs or control
authority. Control-statement composition is defined by ADR 0026.

Normal customs processing ends only after release has been authorised and the
released handoff has been physically confirmed. Postal Sorting cannot infer or
manufacture that release. A later valid control statement may open the
retrieval process defined by ADR 0027.

This decision extends the bounded concerns in ADR 0002 and the integrated line
in ADR 0016. It supersedes only the ADR 0019 clause that makes the downstream
sorter a terminal external adapter and excludes its internal topology. It also
supersedes the ADR 0024 wording that calls the normal released import sort path
a downstream sorter; the outward-route decision itself is unchanged. The
remaining ADR 0019 topology and lifecycle rules stay in force.

## Consequences

Customs and postal sorting remain separate domains while sharing truthful
physical tracking and reconciliation. The product can model a complete centre
without copying a legacy sorter architecture. More topology, state, and
simulation cases enter the product boundary.

## Verification

Architecture tests must prevent Postal Sorting from creating customs release
authority. Simulation covers recognition success, no-read, ambiguity, timeout,
command rejection, accepted-but-unconfirmed commands, exception routing, and
released import handoff. Synthetic contract tests cover each supported sorter
adapter without publishing restricted material.
