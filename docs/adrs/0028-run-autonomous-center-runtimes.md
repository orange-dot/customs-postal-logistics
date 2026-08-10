# ADR 0028: Run Autonomous Center Runtimes

Status: Accepted (2026-08-10)

## Context

The product must support many processing centres, potentially tens of them,
with the same contracts and behaviour but different physical layouts and
enabled capabilities. Centre machinery cannot become unsafe or unavailable
because a wide-area link or network service is slow. Separate location forks
would also make policy and safety behaviour drift.

## Decision

Each centre runs an autonomous `Center Runtime` from one product codebase. It
contains the local Registration, Line Handling, X-ray, Customs Control,
Independent Control Integration, Postal Sorting, and adapter capabilities that
its validated `CenterProfile` enables. Profiles select only code-defined
capabilities, topology nodes, mappings, and bounded policy values; they cannot
introduce executable types or scripts.

The Center Runtime is authoritative for its sensor observations, physical
state, commands, confirmations, local processing history, and local custody
facts. Every actuator decision is made locally. No DP1, DP2, x-ray, inspection,
sorting, or safety path synchronously depends on a wide-area network or the
Network Core.

Network plans and configuration packages are versioned and carry explicit
effective and expiry times. While disconnected, a centre:

- continues flows covered by a currently valid local package;
- queues outbound facts durably;
- after expiry, continues only the flows for which that package explicitly
  permits last-known-good operation; and
- sends any flow requiring fresh authority, data, or a non-permitted expired
  rule to its configured safe exception path.

Unavailable network services never imply customs release. A centre always
retains locally executable safe destinations and reconciliation workflows.

The initial deployment unit is a modular centre application with isolated
hardware and external-contract adapters where fault boundaries require them.
Splitting a centre into microservices, adopting a distributed actor runtime, or
assigning one process per item requires measured evidence and another ADR.

## Consequences

Centres keep operating safely during wide-area and Core outages, and all sites
share one behavioural model. Deployment packages require explicit validity and
fallback semantics, while local storage and outboxes must tolerate extended
disconnection.

## Verification

Site-profile conformance tests prove that only supported capabilities and
topology vocabulary can be selected. Offline tests cover valid, expired,
last-known-good-permitted, and fresh-authority-required flows.
Hardware-in-the-loop or simulation evidence must show that loss of every
network dependency cannot produce an actuator release or false physical
confirmation.
