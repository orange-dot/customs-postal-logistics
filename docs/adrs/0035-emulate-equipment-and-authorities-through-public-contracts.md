# ADR 0035: Emulate Equipment And Authorities Through Public Contracts

Status: Accepted (2026-08-10)

## Context

The centre depends on equipment and authorities that are unavailable during
normal development. Their behaviours include asynchronous results, duplicate
messages, late reversals, multiple logical roles, and failures that a simple
success stub cannot express. Some historical contracts are also unsuitable for
a public repository.

## Decision

Provide scriptable and interactive emulators behind the public versioned ports
defined for real adapters. An emulator has its own state and communicates only
through its boundary; it cannot read or alter a Center Runtime database to
manufacture an outcome.

The baseline emulator catalogue includes:

- **X-ray Equipment Emulator:** station readiness, acquisition request and
  acceptance, item entry/exit, correlation identifiers, evidence-reference
  readiness, timeout, unavailable, device fault, and correlation mismatch. It
  treats image content as an optional opaque synthetic fixture and does not
  simulate radiation, image reconstruction, or detection algorithms. Physical
  entry and exit originate in the Plant Simulator; the x-ray emulator cannot
  invent item presence.
- **Independent Control Simulator:** positive and restrictive source
  statements, pre-DP2 interception, post-DP2 retrieval, a
  `ManualInspection` requirement, a new restriction after manual resolution,
  and a separate postal sort-cell proposal. It supports delay, duplication,
  reordering, accept-then-restrict transitions, unavailability, malformed data,
  and failed authentication. Its control and sorting roles remain separate.
- **Postal Equipment Emulator:** scanner/image observations, recognition
  success, no-read, multiple candidates, timeout, sort-controller acceptance,
  and controller fault. Physical route, wrong-destination, and full-chute facts
  originate in the Plant Simulator and are correlated through the controller
  boundary; the postal emulator cannot confirm them independently.
- **Registration and EDI Simulators:** initial registration, later enrichment,
  aliases, cancellation, zero/one/multiple EDI candidates, source conflict,
  stale data, unavailable service, and invalid response.
- **Customs and Operator Simulators:** automatic, remote, and manual authority
  statements; evidence-version changes; delayed decisions; scoped resolution;
  and attributed cancellation.
- **Exchange Peer Simulator:** acknowledgements, duplicates, gaps, reordering,
  unsupported versions, custody discrepancies, and delayed retrieval delivery.
- **Network Control-Plane Simulator:** versioned centre registry, capability,
  trust, schema, and approved network packages, including validity, expiry,
  unavailable publication, and loss of simulated quorum. It has no item-level
  hold/intercept or physical-command operation.

Simulated authorities use a simulation-only trust domain that a production
profile cannot accept. An emulator returning success is never sufficient to
claim a physical outcome; command acceptance, action, and confirmation remain
separate according to the production contract.

The public contracts use generic domain language and synthetic fixtures. Exact
historical or vendor protocol emulators, mappings, schemas, and captures live
only in optional private adapter packs outside this repository. Such a pack
must implement the same public port and pass the public conformance suite; the
public build and baseline scenarios cannot depend on it.

## Consequences

All unavailable integrations can participate in realistic end-to-end tests
without publishing private material. Maintaining stateful emulators costs more
than mocks, but prevents tests from depending on impossible success behaviour.

## Verification

Each emulator passes boundary conformance tests for success, every closed
failure outcome, duplicate and late delivery, attribution, and contract
versioning. Tests prove the public build has no dependency on a private pack,
and that simulation trust material is rejected by production profiles.
