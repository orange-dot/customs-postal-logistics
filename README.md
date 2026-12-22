# Customs Postal Logistics

[![CI](https://github.com/orange-dot/customs-postal-logistics/actions/workflows/ci.yml/badge.svg)](https://github.com/orange-dot/customs-postal-logistics/actions/workflows/ci.yml)
[![Acceptance](https://github.com/orange-dot/customs-postal-logistics/actions/workflows/acceptance.yml/badge.svg)](https://github.com/orange-dot/customs-postal-logistics/actions/workflows/acceptance.yml)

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

The product is configuration-driven within those boundaries. Approved
operator, jurisdiction, centre, and equipment variation is expressed through
typed, versioned operational artifacts that are validated, simulated,
approved, activated locally, and retained through physical execution.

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
- governed operational configuration releases with exact artifact provenance,
  validity, local activation, replay, revocation, and safe absence behaviour;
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

## Configuration-driven integration

Stable product code defines the reviewed capabilities, authority boundaries,
typed topology, workflow primitives, physical-confirmation rules, and safety
invariants. Configuration defines how a particular operator and centre use
those capabilities. It cannot add executable scripts, invent new domain
semantics, weaken restrictive decisions, or replace certified machine safety.

An immutable operational configuration release resolves exact versions of
external mappings, approved policy, a `CenterProfile`, local plans, and network
constraints. Candidate changes are validated and compared through deterministic
simulation before authenticated publication. Each executed decision retains the
release, rule, plan, topology, and adapter provenance needed to explain its
physical result.

The full authoring, distribution, behavioural-diff, and cross-artifact
activation platform remains docs-first. The current executable configuration
claim is limited to the bounded profiles and local sort-plan lifecycle named
below. See [Configuration-driven integration](docs/configuration-driven-integration.md).

## Architecture status

The inherited Slice 1 proposals, their review, and the multi-centre and
governed-configuration expansion decisions are closed as one coherent
baseline. ADR 0001 through ADR 0047 are accepted; no architecture proposal
remains implicitly open:

- [Architecture overview](docs/architecture.md)
- [Configuration-driven integration](docs/configuration-driven-integration.md)
- [Simulation and emulation baseline](docs/simulation.md)
- [Implementation Slice 1 backlog](docs/backlog/implementation-slice-1.md)
- [Implementation Slice 2 x-ray backlog](docs/backlog/implementation-slice-2-xray.md)
- [Implementation Slice 4 integrated import line](docs/backlog/implementation-slice-4-integrated-import-line.md)
- [Implementation Slice 5 physically confirmed postal sorting](docs/backlog/implementation-slice-5-postal-sorting.md)
- [Implementation Slice 6 independent control](docs/backlog/implementation-slice-6-independent-control.md)
- [Simulator capability queue](docs/backlog/simulator-capability-queue.md)
- [ADR closure and review resolution](docs/adr-closure.md)
- [ADR index](docs/adrs/index.md)

The broader product remains docs-first. Accepted decisions describe required
implementation and proof boundaries; only components explicitly named below
are executable claims.

The first delivery slice is simulator-first conveyor control. Gates C, S, R,
and A are closed. The executable scope now includes the standalone Conveyor
Plant Simulator, the real Center Runtime Line Handling state machine, its
Modbus TCP client, the in-process proof lane, and the Podman Compose protocol
lane. This does not extend the implementation claim to customs, postal, or
Network Core behaviour.

The non-production plant, independent probe, and simulator evidence tools are
implemented in the separately pinned Go module under `simulator/`. Product
contracts, the functional line-control core, object-oriented I/O shell, host,
and Modbus adapter use the pinned .NET 11 toolchain.

The bounded x-ray work is implemented through a product-ready milestone; it is
not a separate Slice 3.
Standalone Go serial-equipment and Matrix TCP peers pass their own
simulator-ready gate. The C# contracts, pure correlation core, serial adapter,
Matrix adapter, and focused checks are executable. Its former integrated Gate
A is absorbed by Slice 4 Gate A, with `SIM-014` and `SIM-015` retained as
mandatory standalone prerequisites.

Slice 4 adds the integrated Modbus/serial handoff contract and PostgreSQL
transaction/lease contract. Its implementation and canonical acceptance path
are tracked independently from Slice 2 history:

```bash
python3 scripts/run_slice.py --slice 4
```

The Slice 4 evidence claim is limited to the DP1 → x-ray → Customs → DP2
import flow and the separately observed release, inspection, and hold physical
terminals. It does not claim Postal Sorting, EDI, Independent Control,
production compatibility, x-ray mechanics, or hardware safety.

Slice 4 Gate A now closes only with repaired execution-backed evidence: its
virtual lane executes the pure core, its Compose lane reads PostgreSQL state
and history, and the prerequisite manifest must be `pass` for the exact source
tree.

Slice 5 extends the same owner-fenced line from released handoff through postal
recognition, a pinned locally deployed sort plan, Postal Equipment v1
prepare/clear, an atomically claimed integrated Modbus v3 effect, and
plant-confirmed planned or exception routing. Its canonical acceptance path is:

```bash
python3 scripts/run_slice.py --slice 5
```

That gate records fresh Slice 4 and standalone Postal Gate S prerequisites,
runs the eleven-scenario virtual matrix and ten crash cuts, then compares its
normal projection with durable PostgreSQL truth from a real Compose lane. It
does not implement `SQ-005` bulk exchange, EDI, Independent Control, retrieval
execution, dispatch, inter-centre custody, production compatibility, or
hardware safety.

Slice 6 starts Independent Control simulator first. Its synthetic peer and
independent probe cover a bounded `SQ-003` subset: a pre-DP2 intercept
requirement, a post-DP2 retrieval requirement, and cancellation over separate
authenticated control and data channels. They run without Center Runtime:

```bash
python3 scripts/run_independent_control_simulator_gate.py
```

No product component consumes these statements yet. The gate does not claim
decision composition, customs release, physical interception or retrieval, or
production protocol compatibility.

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

Run the standalone x-ray/Matrix simulator-ready gate with:

```bash
python3 scripts/run_xray_simulator_gate.py
```

Run the product-side x-ray contract, correlation, and adapter checks with:

```bash
dotnet run --project tests/XrayChecks/XrayChecks.csproj
```

The standalone gate requires the pinned .NET SDK, Go 1.26.12, and Podman
Compose. If Go is not on `PATH`, pass its executable with `--go /path/to/go`
or set `SIMULATOR_GO`.

Run the complete Slice 1 acceptance gate from the repository root with:

```bash
python3 scripts/run_slice.py --slice 1
```

This command runs two deterministic virtual-time replays and one real Modbus
TCP lane under Podman Compose, validates every evidence bundle, compares the
domain outcomes, and rejects production use of the synthetic profile. When a
host Go executable is absent, it extracts the pinned Go 1.26.12 toolchain from
the Podman image into a temporary directory for `test`, race, and vet checks.
The reviewed passing execution is `slice1-gate-20260810T210633Z`; its ignored
summary is under `artifacts/slice1-gate/`.

## Continuous integration

GitHub Actions runs two SHA-pinned workflows on pull requests and pushes to
`main`. `CI` is the container-free quality lane: it checks the exact .NET and
Go toolchains, locked restore, build, EF migration drift, architecture and
domain checks, Go format/test/race/vet plus `govulncheck`, the direct and
transitive NuGet vulnerability audit, Slopwatch, contract drift, current-tree
and full-history repository safety, production isolation, and database
fail-closed behaviour.

`Acceptance` runs the canonical Slice 1 and Slice 5 commands on a hosted
Ubuntu runner with rootless Podman Compose. Before the functional gates it
builds both digest-pinned application images, emits CycloneDX SBOMs, and fails
on every High or Critical image vulnerability. It also runs nightly and
uploads the generated manifests, projections, invariant verdicts, timelines,
security reports, and logs as a retained evidence artifact. Both workflows
support manual dispatch; manual Acceptance runs may select all gates, Slice 1,
or Slice 5.

Center Runtime exposes health endpoints without authentication. Every
`/simulation/*` control or state route requires the per-run bearer token in
`CPL_SIMULATION_CONTROL_TOKEN`. Profiles bind to loopback by default; a
non-loopback simulation bind also requires
`CPL_ALLOW_NON_LOOPBACK_SIMULATION=true`. The canonical runners generate the
token in memory and pass it only to the Center Runtime and its scenario
coordinator; it is not written to evidence manifests or logs.

## Evidence boundary

Operational documents and legacy code are private evidence. The entire tracked
tree and Git history are public. They may contain only sanitised behavioural
assertions and opaque evidence references. Private addresses, credentials,
packet captures, personal data, equipment registers, real item records, and
proprietary schemas must not be committed.

If any credential found in historical material could still be valid, it must
be rotated or revoked outside this repository.

## License

This repository and its original contents are licensed under the
[GNU Affero General Public License version 3 only](LICENSE)
(`AGPL-3.0-only`). Third-party dependencies and referenced external material
remain subject to their respective licences.
