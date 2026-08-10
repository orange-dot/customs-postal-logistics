# ADR 0038: Keep Core And Center Control In The System Under Test

Status: Accepted (2026-08-10)

## Context

The first simulation baseline placed a Controller/PLC Emulator between the
Center Runtime and the conveyor plant and allowed a network control-plane
substitute during centre development. That boundary does not match the product
being reconstructed.

The Network Coordination Core and the Center Runtime are both product
applications. Conveyor sequencing and control belong to the Center Runtime;
the unavailable part of the development environment is the physical conveyor
and its field I/O. Replacing either application with an emulator would avoid
testing behaviour that the product must own.

## Decision

The Network Coordination Core and every participating Center Runtime remain
systems under test. No emulator may implement their product behaviour.

The Center Runtime contains the one logical line-control owner for each
physical line. Domain modules issue typed movement or route intentions to that
owner. The line-control owner performs sequencing, emits actuator commands,
reads field observations, reconciles requested and observed state, and
produces truthful confirmations. Protocol adapters may be isolated processes,
but they do not own sequencing or business decisions.

The conveyor simulation boundary is:

`Center Runtime → Modbus TCP → Conveyor Plant Simulator`

The Center Runtime is the Modbus TCP client, traditionally called the master.
The Conveyor Plant Simulator is the Modbus TCP server, traditionally called
the slave. The simulator exposes synthetic field I/O and owns only physical
plant state: item motion, sensors, encoders, drives, motors, stops, gates,
diverters, station occupancy, equipment faults, jams, and equipment-side
safety reactions. It does not select customs, postal, or retrieval outcomes
and it does not implement the Center Runtime's control sequence.

Emergency stops and protective interlocks that are physically independent of
application software remain equipment responsibilities and are represented at
the plant boundary. This decision does not claim that application control can
replace required hard-wired safety.

A profile that exercises Core behaviour runs actual Core nodes. A scenario
that does not need Core behaviour may omit the Core and start a Center Runtime
from a reviewed synthetic package fixture. Such a fixture is fixed input, not
a service or Core emulator. Any dynamic package publication, quorum, registry,
analytics, or projection behaviour must come from the real Core application.

This ADR partially supersedes:

- ADR 0034's `Center Runtime → Controller/PLC Emulator → Conveyor Plant
  Simulator` boundary and every assignment of Center Runtime sequencing or
  actuation logic to that emulator. ADR 0034's deterministic plant model,
  physical entities, topology, clock, faults, and physical invariants remain
  accepted.
- ADR 0035's Network Control-Plane Simulator. The other equipment, authority,
  data, and exchange-peer emulators remain accepted.
- ADR 0037's Controller/PLC Emulator and network-package simulator in the
  Docker centre profile. Its three-profile structure, real-runtime rule,
  container-boundary rules, and Kubernetes use of a quorate real Core remain
  accepted.

## Consequences

Simulation exercises the control software that will operate a site instead of
reimplementing it in a test component. The plant simulator becomes a richer
field-device model, while line-control logic must remain deterministic and
testable inside the Center Runtime. Local Core-free tests can be small, but
they cannot claim evidence about Core behaviour.

## Verification

Architecture tests prove that no simulator project implements or is selected
as a Center Runtime or Network Core. Contract tests run the actual line-control
module against both an in-process plant port and the Modbus TCP plant emulator.
Scenario evidence distinguishes a command request, protocol write, observed
field change, physical action, and confirmed route. Distributed tests that
claim publication, quorum, or Core recovery evidence identify the real Core
build and node set in the run manifest.
