# ADR 0016: Model The Integrated Physical Line

Status: Accepted (2026-08-10)

## Context

Registration, DP1, x-ray, DP2, inspection, and onward handling were physically
connected in one automated installation. Treating the x-ray or customs boundary
as an unrelated application would hide the timing and tracking failures that
matter most.

## Decision

The physical line is a first-class domain with a `LineState` owner per line.
It owns:

- active transits and their versions;
- sensor/read observations and predictive position;
- station and decision-surface occupancy;
- requested actuator commands and confirmations;
- line/station health and degraded modes; and
- immutable physical events.

The logical topology includes induction, DP1, the x-ray station, DP2, and named
destinations. The x-ray station is part of this topology even when a separate
process or controller adapter isolates its protocol.

The shared destination vocabulary includes `ReleasedHandoff`,
`CustomsInspection`, `CustomsHold`, `Rework`, `Outward`, and `ManualHandling`.
Site configuration maps these names to physical equipment; domain code contains
no addresses, register numbers, credentials, or vendor frames.

Tracking loss, contradictory occupancy, unhealthy safety-critical equipment,
or an unconfirmed command cannot produce a release confirmation. Recovery is an
explicit operator or reconciliation workflow.

## Consequences

The model reflects the real integrated installation and gives line-wide state a
clear owner. Simulation must cover movement, overlap, collateral diversion,
tracking loss, and equipment failure rather than only per-item decisions.

