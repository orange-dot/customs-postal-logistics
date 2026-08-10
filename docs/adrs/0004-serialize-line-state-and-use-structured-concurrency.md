# ADR 0004: Serialize Line State And Use Structured Concurrency

Status: Accepted (2026-08-10)

## Context

Predictive tracking, station occupancy, and diverter effects are line-wide
state. Independent per-item writers can each be locally correct while producing
an impossible physical line state. The predecessor proposal coupled useful
cancellation guidance to an unproven actor-per-item topology.

## Decision

Each physical line has one logical writer for mutable line state. Commands and
sensor observations enter that writer through bounded queues and are applied in
an explicit order. Slow or optional work cannot block the line-state loop.

I/O operations accept and propagate `CancellationToken`. Background work has an
owned lifetime, bounded capacity, time budget, and observed failure path.
Fire-and-forget work is prohibited unless ownership and error reporting are
explicit.

Pure per-item calculations may run concurrently. Their results are committed by
the line owner only after checking that the transit version is still current.
Concurrency limits come from measurements and deployment policy.

No actor framework, actor per item, or distributed runtime is part of the
baseline. Such a framework may later implement these semantics only after a
measured need and a new ADR.

## Consequences

Physical state has deterministic ownership and backpressure is visible. Some
throughput is traded for correctness at the state mutation point, while pure
work remains parallelisable.

