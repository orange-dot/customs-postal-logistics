# ADR 0022: Correlate Conveyor, X-Ray, And Customs Channels

Status: Accepted (2026-08-10)

## Context

One physical item is named differently by scanner observations, registration,
the conveyor controller, the x-ray subsystem, and a remote customs workstation.
Joining only by barcode or a loose time window can attach an image or decision
to the wrong item.

## Decision

The x-ray boundary uses an explicit correlation record linking:

- `TransitId` and its line-state version;
- `HandlingCaseId` when identity has resolved;
- the selected scheme-aware postal identifier supplied at DP1;
- the adapter's x-ray study/acquisition reference; and
- later external evidence or decision references.

The handoff to the x-ray station and its acknowledgement establish the mapping.
An image or remote decision is accepted only when it resolves to exactly one
active correlation with compatible timing and contract semantics. Barcode and
time may corroborate a mapping but cannot create it alone.

Missing, duplicate, reordered, conflicting, or multiply matched messages have
named outcomes and select a non-release path. Screen synchronisation,
image/evidence arrival, and authority decisions are separate messages even when
a legacy transport multiplexes them.

Image metadata belongs in the domain audit; image bytes remain in an
access-controlled evidence store with independent retention and integrity
controls. Vendor protocols, paths, endpoints, and credentials remain in the
adapter/private deployment configuration.

## Consequences

Cross-channel evidence becomes explainable and fail-closed. The adapter needs a
durable correlation store and realistic fault-injection tests.

