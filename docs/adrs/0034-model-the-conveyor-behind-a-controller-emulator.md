# ADR 0034: Model The Conveyor Behind A Controller Emulator

Status: Accepted (2026-08-10)

## Context

Testing only a high-level route acknowledgement cannot reproduce tracking loss,
overlap at DP2, missed actuation windows, sensor faults, motor faults, or jams.
Conversely, allowing the business runtime to switch individual motors would
collapse the boundary between logistics decisions, controller sequencing, and
machine safety.

A useful plant model needs enough physical time and position to generate real
sensor behaviour, while a full mechanical or three-dimensional simulation
would add cost without improving the current control contracts.

## Decision

The simulated equipment boundary is:

`Center Runtime → Controller/PLC Emulator → Conveyor Plant Simulator`

The Center Runtime sends reviewed high-level commands through its real
controller port. It never directly switches a simulated or real motor. The
Controller/PLC Emulator owns low-level sequences, motor and diverter actuation,
equipment acknowledgements, local interlocks, and safety responses. The Plant
Simulator owns physical state and emits sensor/feedback observations; it knows
nothing about customs authority or postal policy.

The Plant Simulator uses the typed directed topology from ADR 0019 and
deterministic one-dimensional kinematics within each segment. It models at
least:

- conveyor segments, zones, station boundaries, and reviewed graph edges;
- induction/feed devices, accumulation stops, pushers, gates, and chutes;
- items and containers with length, position, velocity, and optional supported
  physical attributes;
- motors and drives with commanded/actual state, acceleration, deceleration,
  slip, overload, and fault state;
- encoders and position feedback;
- beam or presence sensors with rising/falling edges, latency, bounce,
  stuck-on, stuck-off, and missed-read behaviour;
- gates and diverters with commanded/actual position, actuation window,
  latency, failed movement, and confirmation;
- scanner/camera, weighing/dimensioning, x-ray, and postal-equipment trigger
  points with ready, busy, and fault signals, while their data results remain
  owned by the corresponding equipment emulator;
- operator controls and indicators that participate in the controller I/O
  contract;
- station occupancy, chute capacity, overlap, collision-risk, blockage, and
  jam state; and
- emergency stop and safety-interlock state.

The model advances from an injected simulation clock and a deterministically
ordered event queue. Equal inputs, model version, topology, seed, and clock mode
must produce the same physical event trace. Fault injection is a scheduled
plant input and is distinguishable from a controller command or observed
failure.

Sensors, motors, items, and diverters are typed entities inside the plant
model, not individual containers, processes, or network services. Controller
and plant are separate logical modules; fast tests may host them together,
while integration profiles may isolate them across a process boundary.
New physical element kinds require code, deterministic behaviour, tests, and
ADR review; a scenario file cannot invent an element kind.

Full two- or three-dimensional rigid-body physics, material deformation, and
vendor drive electronics are outside the baseline. A future higher-fidelity
engine may replace the plant behind the same typed boundary after conformance
tests and a new ADR; it cannot change controller or domain semantics.

## Consequences

The simulator can reproduce the timing and physical ambiguity relevant to DP1,
x-ray handoff, DP2, postal sorting, and retrieval without becoming a mechanical
design tool. Controller sequencing and plant physics require separate state
models and synchronization.

## Verification

Golden and generated tests cover normal travel, acceleration, sensor edges,
overlap, tracking loss, slip, jam, emergency stop, a late/stuck diverter,
accepted-but-unconfirmed commands, and restart/reconciliation. Invariants prove
that safety interlocks dominate business commands and that no physical
confirmation is emitted before the simulated item reaches the confirmed route.
