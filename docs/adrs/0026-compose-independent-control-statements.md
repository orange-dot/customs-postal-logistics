# ADR 0026: Compose Independent Control Statements

Status: Accepted (2026-08-10)

## Context

The centre receives decisions from independent sources. Customs may authorise
or require control, an independent control authority may require interception,
and Postal Sorting may propose a cell. These statements do not form one simple
authority ladder. In particular, an active restrictive statement must be able
to defeat an acceptance or sort proposal, while a completed manual inspection
must be able to resolve the precise requirements it adjudicated.

Overwriting one source with another would destroy why an item moved and would
make late or contradictory statements impossible to reconstruct.

## Decision

Every recognised source produces immutable, attributed statements. A statement
includes its own identifier, source authority and contract version, subject
identity, action and receipt times, validity, evidence version, and one closed
statement kind. Supported kinds distinguish positive authorisation or route
proposals, restrictive requirements or route vetoes, and resolutions. Only a
configured and authenticated source can contribute to the effective decision.

Source statements coexist in append-only history. A deterministic,
versioned composer derives two outputs without rewriting that history:

1. the set of active control requirements and unresolved contradictions; and
2. the effective logical physical route for the current position and topology.

The composer applies these rules:

- equipment safety interlocks and loss of physical truth are absolute and are
  outside business adjudication;
- a valid manual-inspection resolution is the highest adjudication result, but
  it closes only the business requirements and route vetoes whose identifiers
  and evidence versions it explicitly references;
- after resolved statements are removed, any active authenticated restrictive
  statement defeats every positive acceptance or sort proposal, regardless of
  the nominal level of the positive source;
- an active independent interception requirement has the highest physical
  execution priority among remaining business routes and requests the first
  safe interception opportunity;
- an authorised independent statement may require `ManualInspection`, whose
  eventual resolution can close that exact statement under the rule above;
- customs inspection, customs hold, and other restrictive destinations precede
  a positive postal sort destination, so a remote customs restriction can veto
  a previously proposed sort cell; and
- missing, stale, ambiguous, contradictory, or unauthenticated input cannot
  produce release or a positive sort route.

A new restrictive statement received after manual resolution is not silently
covered by the older resolution. It opens a new control episode and requires a
new explicit resolution. The prior episode and its outcome remain immutable.
Closing an active obligation does not delete or lower the recorded
`ScreeningRequirement`; completion and resolution are additional evidence, as
required by ADR 0017.

The effective route is a request to the local line owner. Adapter acceptance,
actuator command, and physical route confirmation are separate facts. No
decision source can claim physical success.

## Consequences

The system preserves independent authority while producing one executable
route at each physical deadline. Restrictive dominance is conservative and may
increase exception handling, but no acceptance can erase a still-active veto.
Manual adjudication remains powerful without becoming an open-ended waiver for
future evidence.

## Verification

Table-driven tests cover every pair and representative sets of positive,
restrictive, resolved, stale, conflicting, and late statements. Property tests
prove that adding an unresolved restrictive statement cannot make a route less
restrictive, and that resolving one referenced statement cannot resolve an
unreferenced or later statement. Replay must reproduce the same active set and
route from the same versioned inputs.
