# ADR 0030: Model Network Journeys, Visits, Dispatches, And Custody

Status: Accepted (2026-08-10)

## Context

The local identifiers from ADR 0023 distinguish a postal identity, handling
case, and physical transit. A multi-centre product additionally needs to join
the same journey across visits and dispatches without pretending that a barcode
is globally unique or that departure and receipt are one atomic event.

Retrieval after dispatch also needs an honest answer to who last had confirmed
physical custody.

## Decision

The network model adds these technical identifiers:

- `PostalJourneyId` correlates one item journey across centres. It is generated
  by the product, is not an externally assigned postal identifier, and does not
  replace or get printed as one.
- `CenterVisitId` identifies one continuous arrival-to-departure presence at a
  centre. Re-entry after confirmed departure creates a new visit.
- `ControlEpisodeId` identifies one composition and resolution episode. A new
  restrictive statement after a completed manual resolution starts a new
  episode.
- `DispatchId` identifies one sender-owned dispatch and manifest.

Every exchanged technical identifier declares its uniqueness scope and issuer.
`PostalJourneyId` is collision-resistant across the network. Centre-issued
visit, case, transit, episode, and dispatch identifiers are paired with the
registered `CenterId` at network boundaries unless their type already provides
network-wide uniqueness. Opaque typed values are used instead of concatenating
barcodes or location strings.

`HandlingCaseId` remains the key for a local controlled handling case inside a
centre visit, and `TransitId` remains the key for one physical induction. A
visit may contain multiple handling cases, a case may contain multiple
transits, and a dispatch may contain multiple containers and journey entries.
`ContainerIdentifier` keeps its separate physical grouping semantics.

Custody transfer uses three explicit phases:

1. `SenderCustody` remains active while the sender prepares the dispatch.
2. A sender-owned positive physical dispatch-handoff confirmation starts
   `InTransitCustody`.
3. A receiver-owned positive physical receipt confirmation starts
   `ReceiverCustody` and closes the in-transit phase.

A command, planned departure, manifest publication, or message acknowledgement
does not transfer custody. If the sender reports departure and the receiver has
not confirmed receipt, custody remains explicitly in transit. If facts
conflict, the system opens reconciliation and retains both source statements;
it never fabricates the missing transition.

External postal identifiers and aliases are indexed attributes of the journey,
not network stream keys. Identity correction links attributed observations and
preserves prior values. Unidentified physical items and unexpected receipt are
represented by local visit and handling identifiers until reconciliation; the
system does not mint a postal identity.

This decision extends ADR 0023; it does not alter the meaning of its existing
identifiers.

## Consequences

The product can locate the last confirmed custody context and correlate a
journey across many centres without global barcode assumptions. More
identifiers must be carried at boundaries, and unresolved transport gaps remain
visible as in-transit reconciliation rather than being assigned optimistically
to either centre.

## Verification

Tests cover repeated visits to one centre, re-induction, multi-container
dispatches, an unidentified receipt, departure without receipt, receipt without
a known manifest, duplicates, and conflicting custody facts. Invariants prove
that only positive physical handoff and receipt confirmations advance custody.
