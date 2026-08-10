# ADR 0027: Use Position-Aware Interception And Retrieval

Status: Accepted (2026-08-10)

## Context

A valid restrictive statement can arrive while an item is approaching DP2,
after it has crossed DP2, after it has entered postal sorting, or after it has
left the centre. Calling all of these cases a late-decision incident is not an
operational model. The system must attempt control at the first place that can
still act, without pretending that a remote request is a physical interception.

## Decision

Control execution is selected from the item's last confirmed position and
custody state:

1. **Before DP2:** replace the pending route when it is still safe, otherwise
   arm interception at the first reachable local control point.
2. **At DP2:** use the set-valued restrictive command and confirmation contract
   from ADR 0021.
3. **After DP2 but before confirmed dispatch:** open a same-centre retrieval and
   intercept at the first known postal-processing location able to divert the
   item safely.
4. **After confirmed dispatch:** publish a durable inter-centre retrieval
   directive for the in-transit or receiving custody context. The next centre
   that obtains physical control attempts interception at its first safe
   processing location.

`Dp2Crossed`, a requested release route, controller acceptance, and physical
release-path confirmation are different facts. Passing DP2 does not erase an
active control requirement. A valid restrictive statement received after a
previously authorised handoff opens a new control episode; it does not rewrite
the earlier release history.

A retrieval has an explicit lifecycle that distinguishes at least requested,
validated, location-known or location-unknown, armed, commanded, physically
confirmed, completed, cancelled, and reconciliation-required outcomes. Only
the line owner at the item's current centre can issue an actuator command. A
network service may relay a source-attributed directive but cannot report a
physical hold or interception.

Cancellation is itself attributed authority: it must come from the source that
owns the active requirement or from a valid requirement-scoped manual
resolution. A timeout, transport acknowledgement, analytic finding, or network
operator action cannot cancel retrieval.

If the item cannot be located, a command is not confirmed, or no controllable
processing location remains, the retrieval stays unresolved and is escalated
with its last known custody and evidence. Timeout never converts it to success
or release.

This decision supersedes only the ADR 0015 rule that treats every decision
after confirmed release solely as an incident. The append-only customs history,
non-blocking line, and safe physical-deadline behaviour in ADR 0015 remain in
force.

## Consequences

Late control becomes an executable, auditable workflow across postal handling
instead of a log entry. Retrieval may span centres and take longer than a local
diversion, so location uncertainty and unresolved outcomes remain visible.

## Verification

Simulation covers a statement arriving before DP2, during a DP2 surface
snapshot, after DP2 in local sorting, after dispatch but before receipt, and
after receipt at another centre. Tests prove that a relayed directive alone
cannot create a physical confirmation and that an unresolved timeout never
becomes a successful retrieval.
