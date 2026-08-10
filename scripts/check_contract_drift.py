#!/usr/bin/env python3
"""Reject drift between Slice 1 public fixtures and typed product contracts."""

from __future__ import annotations

import json
import re
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]


def main() -> int:
    errors: list[str] = []
    profile = json.loads(
        (ROOT / "contracts/simulation/synthetic-conveyor-v1.json").read_text(encoding="utf-8")
    )
    profile_signals = {signal["name"] for signal in profile["signals"]}
    source = (ROOT / "src/LineHandling.Runtime/ConveyorSignals.cs").read_text(encoding="utf-8")
    product_signals = set(re.findall(r'new\("([a-z0-9_]+)"\)', source))
    lifecycle_registers = {"observation_quality", "connection_epoch", "restart_count"}
    if product_signals != profile_signals - lifecycle_registers:
        errors.append(
            "ConveyorSignals drifted from the synthetic profile: "
            f"product={sorted(product_signals)} profile={sorted(profile_signals - lifecycle_registers)}"
        )

    scenario = json.loads(
        (ROOT / "scenarios/slice/SIM-013-modbus-reconnect-stale-state.json").read_text(
            encoding="utf-8"
        )
    )
    schema = json.loads(
        (ROOT / "contracts/simulation/schema/slice-scenario-v1.schema.json").read_text(
            encoding="utf-8"
        )
    )
    properties = schema["properties"]
    for name in ("scenarioId", "schemaVersion", "seed", "profileId", "stepMs", "maxSimulationTimeMs"):
        if scenario.get(name) != properties[name]["const"]:
            errors.append(f"SIM-013 {name} drifted from its schema const")
    if scenario.get("expectedInvariants") != properties["expectedInvariants"]["const"]:
        errors.append("SIM-013 invariant vocabulary drifted from its schema")

    event_schema = json.loads(
        (ROOT / "contracts/simulation/schema/slice-evidence-event-v1.schema.json").read_text(
            encoding="utf-8"
        )
    )
    event_kinds = set(event_schema["properties"]["kind"]["enum"])
    required_event_kinds = {
        "write_rejected",
        "stale_read_returned",
        "connection_state_changed",
        "plant_restarted",
        "reconciliation_started",
        "line_state_changed",
        "physical_confirmation_emitted",
        "sensor_edge",
    }
    if not required_event_kinds <= event_kinds:
        errors.append("Slice evidence schema is missing acceptance event kinds")

    if errors:
        for error in errors:
            print(f"ERROR: {error}")
        return 1
    print("Slice 1 contract drift check passed: product signals, SIM-013, and evidence vocabulary agree.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
