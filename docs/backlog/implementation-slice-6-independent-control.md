# Implementation Slice 6 — Independent Control

Status: Gates C and S closed; Gates R and A not started (2026-12-22)

This slice implements [ADR 0026](../adrs/0026-compose-independent-control-statements.md)
and [ADR 0027](../adrs/0027-use-position-aware-interception-and-retrieval.md)
under the simulator-first order of
[ADR 0040](../adrs/0040-build-delivery-slices-simulator-first.md). It takes the
smallest useful part of `SQ-003` from the
[simulator capability queue](simulator-capability-queue.md) and stops at the
simulator-ready gate. Product work needs separate approval.

## Outcome

An independent authority can require that one item be stopped before DP2 or
retrieved after DP2, and can cancel exactly that requirement. A cancellation
closes the referenced requirement. It never means customs release, and nothing
else on either channel closes a requirement.

## Experiment boundary

The peer simulator and an independent probe run as local processes. There is
no Center Runtime, plant, database, or container in the run.

The evidence supports these claims about the public synthetic contract:

- control and data channels authenticate, heartbeat, fail, and reconnect
  separately;
- a requirement issued while its channel is down is delivered after reconnect;
- duplicate, delayed, reordered, malformed, unknown, and identity-reusing input
  each has an explicit outcome;
- in every tested race a requirement is cancelled at most once, and only by an
  accepted cancellation that references it; and
- receipts, heartbeats, and completed transfers leave requirement state
  unchanged.

The evidence does not support claims about:

- compatibility with any production or historical protocol;
- production authentication, or confidentiality and per-message authenticity
  after the handshake;
- decision composition, restrictive dominance, or route selection in Center
  Runtime;
- physical interception, retrieval, or confirmation;
- customs release; or
- throughput and production timing.

The probe keeps a small reference reading of the statement stream as a test
oracle. It is not the product decision composer.

## Contract

The public files are:

- `contracts/simulation/synthetic-independent-control-v1.json`;
- `contracts/simulation/schema/independent-control-scenario-v1.schema.json`; and
- `scenarios/independent-control/SIM-017-independent-control-boundary.json`.

Each channel is its own TCP stream of four-byte big-endian length-framed UTF-8
JSON, bounded at 64 KiB. This is a synthetic profile selected under ADR 0035,
not a statement about any real peer. The codec is confined to one package, so
an optional private codec pack can replace it outside this repository.

| Subject | Rule |
|---|---|
| Authentication | Both ends prove a per-run key by HMAC challenge, separately on each channel. The key comes from the environment and is never written to evidence. |
| Statement kind | `InterceptBeforeDp2` and `RetrieveAfterDp2` name the requested regime. They do not report item position; ADR 0027 leaves that to the line owner. |
| Cancellation | It must come from the same authority, name the same subject, and reference one active requirement. |
| Identity | A message identity with the same content is a duplicate. The same identity with other content is a conflict, and the first content stands. |
| Order | Peer epoch and source sequence order the history. A gap does not delay a requirement; a cancellation takes effect only once the sequence before it is complete. |
| Heartbeat | It carries the highest issued sequence, so a consumer can see that a statement is missing. It is not a business fact. |
| Reconnect | The consumer resumes after its last applied sequence. An unknown epoch returns `HistoryUnavailable`, which never means that no requirement exists. |
| Invalid frame | Only the affected channel closes. The statement stays in history and is delivered again after reconnect. |
| Validity | The field is carried because ADR 0026 requires it. Expiry never closes a requirement here. |

## Dependency-ordered work

1. **Gate C — Contract ready:** profile, scenario schema, `SIM-017` cases, and
   claim boundary.
2. **Gate S — Simulator ready:** `independentcontrold`, the independent probe,
   conformance tests, production refusal, and the standalone gate.
3. **Gate R — Product ready:** typed statement contract, Independent Control
   adapter, durable statement history, and the composer inputs required by
   ADR 0026. Not started.
4. **Gate A — Slice accepted:** the real Center Runtime with the ready peers.
   The first integrated scenario is `SIM-003`, followed by `SIM-004`. Not
   started.

Gate R may not start before Gate S passes.

## Gate S — acceptance

The one acceptance command, run from the repository root, is:

```bash
python3 scripts/run_independent_control_simulator_gate.py
```

It checks documentation, public safety, contract drift, and Go format, tests,
race detector, and vet. It then runs every `SIM-017` case twice, each against a
fresh peer process on kernel-selected loopback ports, and compares the recorded
projections with the scenario and with each other. The probe does not import
the simulator codec. It needs Go 1.26.12 and no container runtime.

This is a wall-clock protocol lane. The deterministic lane is the Go test suite
of the peer state machine, including seeded random interleavings.

Expected artifacts, all ignored by Git:

- `artifacts/independent-control-simulator-gate/<GateId>/` with
  `gate-summary.json`, logs, and per-case results; and
- `artifacts/simulation/<SimulationRunId>/` with `run-manifest.json`,
  `resolved-scenario.json`, `timeline.ndjson`, `projections.json`,
  `invariants.json`, `metrics.json`, and `summary.md`.

## Scenario identity

`SIM-017` is new and belongs to the standalone boundary. `SIM-003`, `SIM-004`,
and `SIM-006` already require physical confirmation or manual resolution in an
integrated run, so this gate neither uses nor claims them.

## Deferred `SQ-003` behaviour

- positive statements, and positive-then-restrictive sequences;
- the separate postal destination proposal and its mapping path;
- the `ManualInspection` requirement, its resolution, and a new restriction
  after resolution (`SIM-006`);
- execution notification from the consumer;
- reconciliation and statistics observations;
- partial snapshots and address fields; a snapshot carries only identities and
  present or absent synthetic evidence;
- expiry behaviour for statement validity;
- peer restart with a new epoch; only the refusal of an unknown epoch is
  covered; and
- the optional private codec pack.

Packaging the peer in the simulator container image is deferred to Gate A,
which is the first consumer of an image.

## Decision for Gate R

When the requested regime disagrees with the confirmed item position, the
confirmed position selects the execution regime, as ADR 0027 already requires.
The disagreement is recorded with the statement. It neither rejects nor closes
the requirement. This gate does not exercise that rule, because the peer does
not know item position.

## Remaining unknowns

Production authentication, timing, delivery guarantees, and authority
identities remain open.
