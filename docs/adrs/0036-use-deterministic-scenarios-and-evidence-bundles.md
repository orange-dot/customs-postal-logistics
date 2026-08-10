# ADR 0036: Use Deterministic Scenarios And Evidence Bundles

Status: Accepted (2026-08-10)

## Context

A simulation that cannot reproduce a failure is useful only as a visual demo.
Physical timing, asynchronous decisions, operator actions, random generation,
and distributed faults must be captured well enough to replay a run and judge
its invariants. Interactive operation must not create an unrecorded path that
scripted tests cannot reproduce.

## Decision

Every simulation starts from a versioned, data-only scenario. A scenario
declares:

- `ScenarioId`, schema version, description, and deterministic seed;
- execution profile and clock mode;
- centre, topology, plant, network-plan, policy, contract, and model versions;
- synthetic initial items, containers, visits, dispatches, and source state;
- scheduled inductions, external statements, operator actions, network events,
  and typed fault injections;
- stop conditions and resource/time bounds; and
- named expected invariants and optional expected event patterns.

Scenario files may instantiate only code-defined event, device, and fault kinds.
They cannot contain arbitrary executable scripts or invent topology node types.
A resolved scenario records defaults and generated values before execution.

The default proof mode uses one deterministic virtual clock and a stable event
ordering rule. Domain code obtains time through its existing ports; it does not
read process wall time. Source action time, received time, and monotonic
simulation time remain separate. A wall-clock mode is available for interactive,
protocol, load, and operational tests, but its evidence is labelled
non-deterministic unless replayed successfully in virtual time.

The interactive web console is a scenario client, not a privileged state
editor. It provides topology and item visualization, pause, resume, single-step,
speed control, inspection, and injection of typed items, statements, operator
actions, and faults. Every interaction is appended to the run input timeline
and can be exported as a resolved replay scenario. It cannot mutate a Center
Runtime or plant database directly.

Every run has a `SimulationRunId`, a named experiment boundary, and an evidence
directory under `artifacts/simulation/<SimulationRunId>/`. The required bundle
contains at least:

- `run-manifest.json` with scenario, build, package, model, seed, profile, and
  clock provenance;
- `resolved-scenario.json`;
- `timeline.ndjson` containing attributed inputs, observations, commands,
  acknowledgements, confirmations, and state transitions;
- `invariants.json` with pass, fail, or not-evaluated status and evidence
  references;
- `metrics.json`;
- component logs or references to their retained locations; and
- `summary.md` separating the intended baseline, this run's result, and
  remaining unknowns.

Generated run directories are ignored by Git. A small synthetic scenario or
sanitised reference bundle may be committed deliberately when it is stable,
reviewed, and public-safe. A run missing its manifest, resolved inputs, or
invariant verdict is exploratory evidence and cannot be cited as a passed proof
run.

The first implementation slice must expose one documented repository-root
command that runs any checked-in scenario and writes this bundle. Until that
runner exists, the repository remains docs-first and makes no executable
simulation claim.

## Consequences

Failures from generated, interactive, container, and distributed runs can be
replayed and compared. Evidence storage and schema evolution become maintained
contracts, and wall-clock demonstrations are explicitly weaker than
deterministic proof runs.

## Verification

Replay tests run one scenario repeatedly and compare its normalized timeline
and invariant verdicts. UI tests export an interactive session and reproduce it
without the UI. Schema tests reject arbitrary code, unknown event kinds,
missing bounds, or unresolved versions. Evidence validation rejects incomplete
or mixed-run bundles.
