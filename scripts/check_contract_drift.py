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

    integrated = json.loads(
        (ROOT / "contracts/simulation/synthetic-integrated-line-v2.json").read_text(encoding="utf-8")
    )
    integrated_source = (ROOT / "simulator/internal/integratedline/device.go").read_text(encoding="utf-8")
    modbus_source = (ROOT / "src/LineHandling.Modbus/IntegratedModbusClient.cs").read_text(encoding="utf-8")
    for value in (100, 200, 34, integrated["snapshotBlock"]["maxDp1Candidates"]):
        if str(value) not in integrated_source or str(value) not in modbus_source:
            errors.append(f"integrated Modbus v2 constant {value} drifted between profile, simulator, and adapter")
    if integrated["physicalTruth"]["confirmations"] != [
        "released_handoff_confirmed",
        "customs_inspection_confirmed",
        "customs_hold_confirmed",
    ]:
        errors.append("integrated Modbus v2 physical confirmation vocabulary drifted")

    xray_v2 = json.loads(
        (ROOT / "contracts/simulation/synthetic-xray-v2.json").read_text(encoding="utf-8")
    )
    xray_go = (ROOT / "simulator/internal/xrayserialv2/protocol.go").read_text(encoding="utf-8")
    xray_cs = (ROOT / "src/Xray.Serial/XrayV2Wire.cs").read_text(encoding="utf-8")
    if xray_v2["frame"]["frameVersion"] != 2 or "FrameVersion = byte(2)" not in xray_go or "frame[2] = 2" not in xray_cs:
        errors.append("X-ray serial v2 frame version drifted")
    for status in xray_v2["statuses"]:
        if status not in xray_go:
            errors.append(f"X-ray v2 simulator lacks status {status}")

    schema = json.loads(
        (ROOT / "contracts/simulation/schema/slice4-scenario-v1.schema.json").read_text(encoding="utf-8")
    )
    required_slice4 = set(schema["required"])
    message_ids: set[str] = set()
    for path in sorted((ROOT / "scenarios/slice4").glob("*.json")):
        value = json.loads(path.read_text(encoding="utf-8"))
        if required_slice4 - value.keys():
            errors.append(f"{path.name} lacks required Slice 4 scenario fields")
        if value.get("profiles", {}).get("xray") != "synthetic-xray-v2":
            errors.append(f"{path.name} does not pin X-ray v2")
        for event in value.get("events", []):
            message_id = event.get("messageId")
            if message_id in message_ids:
                errors.append(f"Slice 4 message ID is not globally stable: {message_id}")
            message_ids.add(message_id)

    shared_sources = sorted((ROOT / "src/Shared.Contracts").glob("*.cs"))
    if [path.stem for path in shared_sources] != ["HandlingCaseId", "PostalItemIdentifier", "TransitId"]:
        errors.append("Shared.Contracts surface drifted from the three allowed identities")

    if errors:
        for error in errors:
            print(f"ERROR: {error}")
        return 1
    print("Contract drift check passed: Slice 1 and Slice 4 profiles, adapters, scenarios, and shared identities agree.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
