# ADR 0008: Keep Decision Logic Pure

Status: Accepted (2026-08-10)

## Context

Customs and routing decisions must be reproducible from retained facts and rule
versions. Hidden clocks, identifiers, database reads, network calls, logging,
or mutable global state make replay and explanation unreliable.

## Decision

Core decision functions are deterministic: all facts, rule packs, prior state,
and effective time are inputs; outcomes, state transitions, and requested
effects are outputs.

Clocks, identifier generation, persistence, policy loading, x-ray access,
external authorities, telemetry, and actuators are capabilities owned by the
imperative shell. Domain projects do not reference adapter projects or perform
I/O. Domain events are data and do not dispatch themselves.

The boundary is enforced in three ways:

1. project-reference and namespace architecture tests;
2. analyzers that reject forbidden APIs such as ambient time, random IDs,
   environment access, and direct I/O in core assemblies; and
3. source or IL inspection of method bodies, because signature-only reflection
   tests cannot prove purity.

Every replayable decision records the rule/policy versions and effective time
that were supplied to the function.

## Consequences

Rules are easy to test, replay, and explain. The shell must perform explicit
capability orchestration and persist requested effects reliably.

