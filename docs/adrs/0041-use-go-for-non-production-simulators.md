# ADR 0041: Use Go For Non-Production Simulators

Status: Accepted (2026-08-10)

## Context

ADR 0003 pins .NET 11 and C# 15 for the greenfield product. The first delivery
slice also needs an independently executable conveyor plant, a protocol probe,
and evidence tools. Those programs are non-production peers rather than
product domain modules, and their value depends on small static binaries,
explicit ownership, and inexpensive process-level fault tests.

## Decision

The Center Runtime, Network Core, public product contracts, and product tests
remain on the pinned .NET toolchain. Non-production simulators, independent
protocol probes, and simulator evidence utilities may use a separately pinned
Go toolchain when their implementation stays behind public wire or data
contracts.

Slice 1 pins Go 1.26.5 in the `simulator` module. Go simulator packages are
never referenced by product projects. Shared meaning crosses the language
boundary only through reviewed contract types, versioned synthetic profiles,
data-only scenarios, wire protocols, and conformance evidence.

Go code is standard-library-first. Interfaces are introduced only at a real
consumer boundary, concurrency has explicit ownership and shutdown, and a
dependency requires a recorded evaluation. The Conveyor Plant Simulator owns
only physical plant state and field I/O; Go is not permission to duplicate
Center Runtime sequencing or business policy.

This decision partially supersedes ADR 0003 only where that ADR could be read
as requiring non-production simulator peers to use .NET. All product code and
public product contracts remain governed by ADR 0003.

## Consequences

The repository becomes deliberately polyglot at one process boundary. Build,
security, licensing, and compatibility checks must cover both pinned
toolchains. The simulator remains replaceable because product code has no Go
source dependency.

## Verification

Architecture checks reject product references to `simulator`, Go import checks
keep product code outside the Go module, and conformance runs exercise only
public scenarios, profiles, HTTP control input, and Modbus TCP. Production-mode
startup rejects every simulator endpoint and synthetic profile.
