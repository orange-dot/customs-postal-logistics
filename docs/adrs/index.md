# Architecture Decision Records

All inherited Slice 1 decisions and the successor multi-centre, simulation,
integrated-line, postal-sorting, and governed-configuration expansions are
closed. ADR 0001 through ADR 0047 are `Accepted`. Accepted means
a decision is binding for implementation; it does not mean implementation is
complete.

## Dependency order

1. [ADR 0001](0001-record-architecture-decisions.md) — Record architecture decisions.
2. [ADR 0009](0009-classify-evidence-and-rule-provenance.md) — Classify evidence and rule provenance.
3. [ADR 0002](0002-organize-by-bounded-concern.md) — Organize by bounded concern.
4. [ADR 0003](0003-use-pinned-net-11-preview.md) — Use a pinned .NET 11 preview SDK.
5. [ADR 0005](0005-use-unions-for-closed-domain-alternatives.md) — Use unions for closed domain alternatives.
6. [ADR 0006](0006-use-operation-specific-outcomes.md) — Use operation-specific outcomes.
7. [ADR 0007](0007-parse-external-data-into-typed-values.md) — Parse external data into typed values.
8. [ADR 0023](0023-separate-postal-and-handling-identities.md) — Separate postal and handling identities.
9. [ADR 0030](0030-model-network-journeys-visits-dispatches-and-custody.md) — Model network journeys, visits, dispatches, and custody.
10. [ADR 0008](0008-keep-decision-logic-pure.md) — Keep decision logic pure.
11. [ADR 0013](0013-isolate-versioned-external-contracts.md) — Isolate versioned external contracts.
12. [ADR 0032](0032-model-edi-as-versioned-multi-source-enrichment.md) — Model EDI as versioned multi-source enrichment.
13. [ADR 0016](0016-model-the-integrated-physical-line.md) — Model the integrated physical line.
14. [ADR 0004](0004-serialize-line-state-and-use-structured-concurrency.md) — Serialize line state and use structured concurrency.
15. [ADR 0019](0019-use-typed-topology-and-state-machines.md) — Use typed topology and state machines.
16. [ADR 0025](0025-bring-postal-sorting-into-the-product-boundary.md) — Bring postal sorting into the product boundary.
17. [ADR 0022](0022-correlate-conveyor-xray-and-customs-channels.md) — Correlate conveyor, x-ray, and customs channels.
18. [ADR 0020](0020-make-dp1-an-exhaustive-gate.md) — Make DP1 an exhaustive gate.
19. [ADR 0015](0015-model-customs-decisions-asynchronously.md) — Model customs decisions asynchronously.
20. [ADR 0017](0017-separate-screening-requirement-and-disposition.md) — Separate screening requirement and disposition.
21. [ADR 0026](0026-compose-independent-control-statements.md) — Compose independent control statements.
22. [ADR 0021](0021-make-dp2-a-set-valued-release-boundary.md) — Make DP2 a set-valued release boundary.
23. [ADR 0027](0027-use-position-aware-interception-and-retrieval.md) — Use position-aware interception and retrieval.
24. [ADR 0024](0024-model-outward-exceptions-as-non-import-routes.md) — Model outward exceptions as non-import routes.
25. [ADR 0012](0012-use-date-effective-sdr-rates.md) — Use date-effective SDR rates.
26. [ADR 0010](0010-load-versioned-destination-policy.md) — Load versioned destination policy.
27. [ADR 0011](0011-keep-classification-advisory.md) — Keep classification advisory.
28. [ADR 0014](0014-model-fiscal-and-sanctions-capability-seams.md) — Model fiscal and sanctions capability seams.
29. [ADR 0018](0018-treat-government-feed-as-optional-capability.md) — Treat the government feed as an optional capability.
30. [ADR 0028](0028-run-autonomous-center-runtimes.md) — Run autonomous center runtimes.
31. [ADR 0029](0029-exchange-inter-center-data-around-dispatch-manifests.md) — Exchange inter-center data around dispatch manifests.
32. [ADR 0031](0031-use-a-distributed-network-coordination-core.md) — Use a distributed Network Coordination Core.
33. [ADR 0033](0033-make-simulation-and-emulation-first-class-capabilities.md) — Make simulation and emulation first-class capabilities.
34. [ADR 0034](0034-model-the-conveyor-behind-a-controller-emulator.md) — Model the conveyor behind a controller emulator.
35. [ADR 0035](0035-emulate-equipment-and-authorities-through-public-contracts.md) — Emulate equipment and authorities through public contracts.
36. [ADR 0036](0036-use-deterministic-scenarios-and-evidence-bundles.md) — Use deterministic scenarios and evidence bundles.
37. [ADR 0037](0037-use-layered-container-simulation-profiles.md) — Use layered container simulation profiles.
38. [ADR 0038](0038-keep-core-and-center-control-in-the-system-under-test.md) — Keep Core and center control in the system under test.
39. [ADR 0039](0039-use-modbus-tcp-raw-tcp-and-serial-equipment-boundaries.md) — Use Modbus TCP, raw TCP, and serial equipment boundaries.
40. [ADR 0040](0040-build-delivery-slices-simulator-first.md) — Build delivery slices simulator first.
41. [ADR 0041](0041-use-go-for-non-production-simulators.md) — Use Go for non-production simulators.
42. [ADR 0042](0042-coordinate-main-line-and-xray-ownership.md) — Coordinate main line and x-ray ownership.
43. [ADR 0043](0043-use-postgresql-transactional-runtime-state.md) — Use PostgreSQL transactional runtime state.
44. [ADR 0044](0044-correlate-postal-controller-and-plant-handoff.md) — Correlate postal controller and plant handoff.
45. [ADR 0045](0045-deploy-local-sort-plans-through-the-migrator.md) — Deploy local sort plans through the migrator.
46. [ADR 0046](0046-govern-configuration-as-versioned-operational-releases.md) — Govern configuration as versioned operational releases.
47. [ADR 0047](0047-use-supported-net-11-release.md) — Use the supported .NET 11 release.

## Partial supersession

- ADR 0025 supersedes only ADR 0019's statement that postal sorting is a
  terminal external adapter whose internal topology is outside the product,
  plus ADR 0024's wording that calls the normal released import sort path a
  downstream sorter. ADR 0024's outward-route semantics are unchanged.
- ADR 0027 supersedes only ADR 0015's incident-only treatment of a restrictive
  statement received after confirmed release; the event still raises an
  incident, and it now also starts position-aware retrieval.
- ADR 0038 supersedes ADR 0034's separate Controller/PLC Emulator and its
  ownership of line-control sequencing, ADR 0035's Network Control-Plane
  Simulator, and the corresponding Docker components in ADR 0037. The real
  Center Runtime owns line control, the plant alone is simulated, and Core
  behaviour is exercised only with the real Core.
- All other clauses of ADRs 0015, 0019, 0024, 0034, 0035, and 0037 remain
  accepted and binding.
- ADR 0041 supersedes only ADR 0003's repository-wide language implication for
  non-production simulator peers. Product code and public product contracts
  remain on the pinned .NET toolchain.
- ADR 0046 extends the existing policy-pack, typed-topology, centre-profile,
  network-package, scenario, and local sort-plan decisions with one governed
  cross-artifact release lifecycle. It does not supersede ADR 0019's bounded
  vocabulary or introduce a general-purpose workflow engine.
- ADR 0047 supersedes ADR 0003's selection of a preview SDK and preview
  language version. ADR 0003's choice of .NET 11 and C# 15 union types remains
  in force.

## Status rules

- New decisions start as `Proposed` in a new file and are added to this index.
- `Accepted`, `Rejected`, and `Superseded` are closed states.
- A material change to an accepted decision requires a new ADR that explicitly
  supersedes it.
- Operational policy values may remain deployment inputs only when an ADR
  defines their type, validation, safe absence behaviour, and owner.
