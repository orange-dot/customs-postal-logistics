# Customs Postal Logistics

This public repository is a greenfield reconstruction of an automated
postal-customs logistics system. It is informed by real operational systems,
but it does not copy their source, deployment details, credentials, restricted
protocols, real records, or accidental implementation compromises.

The product supports a network of autonomous processing centres. Within each
centre, postal registration, conveyor handling, x-ray imaging, customs control,
independent interception, and postal sorting form one physically integrated
system with explicit domain boundaries. A distributed Network Coordination
Core supports the network without controlling centre actuators or creating
item-level holds.

## Scope

The accepted product boundary covers:

- registration intake, enrichment, and readiness observations;
- induction and predictive tracking on automated conveyor lines;
- DP1 identity resolution and physical admission;
- x-ray acquisition and multi-channel correlation;
- automatic, remote, and manual customs-control lifecycles;
- independent control statements and restrictive-dominant decision
  composition;
- DP2 release/diversion, late interception, and position-aware retrieval;
- internal postal identification, sort planning, command, confirmation, and
  exception handling;
- generic import, domestic, and inter-centre sorting semantics, with import as
  the first postal-sorting business slice;
- dispatch manifests, custody transfer, and durable inter-centre exchange;
- versioned multi-source postal electronic-data enrichment;
- a logically central, physically distributed network control plane and
  non-authoritative cross-centre analytics;
- deterministic physical-conveyor simulation behind a synthetic Modbus TCP
  field-I/O boundary, down to motor, sensor, and diverter behaviour;
- public emulators for serial x-ray equipment, a raw-TCP Matrix peer,
  independent control, postal equipment, EDI, customs, registration, and
  exchange boundaries; and
- replayable in-process, Docker Compose, and Kubernetes simulation profiles
  that run the real Center Runtime and, when in scope, the real Network Core,
  with an interactive web console and evidence bundles.

Customs and Postal Sorting remain separate concerns. Normal customs processing
ends after an authorised and physically confirmed handoff. A later valid
restrictive statement can open a new retrieval episode, but neither Postal
Sorting nor the Network Core can manufacture customs authority.

## Architecture status

The inherited Slice 1 proposals, their review, and the multi-centre expansion
decisions are closed as one coherent baseline. ADR 0001 through ADR 0041 are
accepted; no architecture proposal remains implicitly open:

- [Architecture overview](docs/architecture.md)
- [Simulation and emulation baseline](docs/simulation.md)
- [Implementation Slice 1 backlog](docs/backlog/implementation-slice-1.md)
- [Simulator capability queue](docs/backlog/simulator-capability-queue.md)
- [ADR closure and review resolution](docs/adr-closure.md)
- [ADR index](docs/adrs/index.md)

The broader product remains docs-first. Accepted decisions describe required
implementation and proof boundaries; only components explicitly named below
are executable claims.

The first delivery slice is simulator-first conveyor control. Its standalone
Conveyor Plant Simulator and conformance gate are implemented and Gate S is
closed; Center Runtime line-control implementation remains intentionally
unstarted behind that gate.

The non-production plant, independent probe, and simulator evidence tools are
implemented in the separately pinned Go module under `simulator/`; product
contracts and product hosts remain on the pinned .NET toolchain.

Validate the closed baseline with:

```bash
python3 scripts/validate_docs.py
```

Build and test the contract and simulator foundations with:

```bash
dotnet build CustomsPostalLogistics.sln -m:1
cd simulator && go test ./...
```

Run the standalone simulator-ready gate from the repository root with:

```bash
python3 scripts/run_simulator_gate.py
```

The gate requires the pinned .NET SDK, Go 1.26.5, and Docker Compose (or the
compatible Podman Compose wrapper). If Go is not on `PATH`, pass its executable
with `--go /path/to/go` or set `SIMULATOR_GO`.

## Evidence boundary

Operational documents and legacy code are private evidence. The entire tracked
tree and Git history are public. They may contain only sanitised behavioural
assertions and opaque evidence references. Private addresses, credentials,
packet captures, personal data, equipment registers, real item records, and
proprietary schemas must not be committed.

If any credential found in historical material could still be valid, it must
be rotated or revoked outside this repository.
