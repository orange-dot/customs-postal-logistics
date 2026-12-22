#!/usr/bin/env python3
"""Reject drift between Slice 1 public fixtures and typed product contracts."""

from __future__ import annotations

import hashlib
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

    postal = json.loads(
        (ROOT / "contracts/simulation/synthetic-postal-equipment-v1.json").read_text(encoding="utf-8")
    )
    postal_go = (ROOT / "simulator/internal/postalprotocol/protocol.go").read_text(encoding="utf-8")
    postal_cs = (ROOT / "src/PostalSorting.Tcp/PostalTcpWire.cs").read_text(encoding="utf-8")
    if postal.get("contractVersion") != "postal-tcp-v1" or postal.get("capacity") != 1:
        errors.append("Postal Equipment v1 contract identity or capacity drifted")
    if postal.get("frame", {}).get("lengthPrefixBytes") != 4 or postal.get("frame", {}).get("maximumBodyBytes") != 65536:
        errors.append("Postal Equipment v1 frame bounds drifted")
    for token in ("postal-tcp-v1", "MaximumBodyBytes", "BigEndian", "sync.Mutex"):
        if token not in postal_go:
            errors.append(f"Postal Equipment Go boundary lacks {token}")
    for token in ("postal-tcp-v1", "MaximumBodyBytes", "ReadUInt32BigEndian", "StrictUtf8"):
        if token not in postal_cs:
            errors.append(f"Postal Equipment C# boundary lacks {token}")

    integrated_v3 = json.loads(
        (ROOT / "contracts/simulation/synthetic-integrated-postal-line-v3.json").read_text(encoding="utf-8")
    )
    v3_go = (ROOT / "simulator/internal/integratedlinev3/device.go").read_text(encoding="utf-8")
    v3_cs = "\n".join(
        (ROOT / relative).read_text(encoding="utf-8")
        for relative in (
            "src/LineHandling.Modbus/IntegratedModbusV3Client.cs",
            "src/LineHandling.Modbus/IntegratedPostalSnapshot.cs",
        )
    )
    if integrated_v3.get("extendsProfile") != "synthetic-integrated-line-v2" or integrated_v3.get("version") != "3":
        errors.append("integrated postal Modbus v3 no longer extends v2")
    if integrated_v3.get("snapshotBlock", {}).get("v2PrefixRegisters") != 34:
        errors.append("integrated postal Modbus v3 lost its 34-register v2 prefix")
    for value in (20, 45, 34):
        if str(value) not in v3_go or str(value) not in v3_cs:
            errors.append(f"integrated postal Modbus v3 constant {value} drifted")
    for token in ("PostalPlannedRoute", "PostalExceptionRoute", "WrongRoute", "FullChute", "OccupancyMismatch"):
        if token not in v3_go:
            errors.append(f"integrated postal Modbus v3 Go mapping lacks {token}")
    for token in ("WritePostalCommandAsync", "PlannedRouteConfirmation", "ExceptionRouteConfirmation", "WrongRoute", "FullChute", "OccupancyMismatch"):
        if token not in v3_cs:
            errors.append(f"integrated postal Modbus v3 C# mapping lacks {token}")

    slice5_schema = json.loads(
        (ROOT / "contracts/simulation/schema/slice5-acceptance-v1.schema.json").read_text(encoding="utf-8")
    )
    slice5_catalog = json.loads(
        (ROOT / "scenarios/slice5/slice5-acceptance-v1.json").read_text(encoding="utf-8")
    )
    if slice5_catalog.get("schemaVersion") != slice5_schema["properties"]["schemaVersion"]["const"] or \
            slice5_catalog.get("profileId") != slice5_schema["properties"]["profileId"]["const"]:
        errors.append("Slice 5 scenario catalog drifted from its schema constants")
    if len(slice5_catalog.get("scenarios", [])) != 11 or len(slice5_catalog.get("crashPoints", [])) != 10:
        errors.append("Slice 5 scenario or crash matrix drifted")
    expected_variants = {
        "planned-route", "no-read", "ambiguity", "timeout", "identity-mismatch",
        "controller-rejection", "full-chute", "wrong-route", "accepted-unconfirmed",
        "restriction-before-claim", "restriction-after-claim",
    }
    if {item.get("variantId") for item in slice5_catalog.get("scenarios", [])} != expected_variants:
        errors.append("Slice 5 scenario variant vocabulary drifted")

    golden = json.loads(
        (ROOT / "contracts/postal/golden/sort-plan-v1.json").read_text(encoding="utf-8")
    )
    canonical = golden.get("canonicalJson", "")
    if hashlib.sha256(canonical.encode("utf-8")).hexdigest() != golden.get("checksum"):
        errors.append("sort-plan golden checksum does not match its canonical UTF-8 projection")

    independent = json.loads(
        (ROOT / "contracts/simulation/synthetic-independent-control-v1.json").read_text(encoding="utf-8")
    )
    independent_go = (ROOT / "simulator/internal/independentprotocol/protocol.go").read_text(encoding="utf-8")
    independent_terms = {
        independent["contractVersion"],
        *independent["statementKinds"],
        *independent["requestResults"],
        *independent["evidenceStates"],
        *(kind for channel in independent["channels"].values() for kinds in channel.values() for kind in kinds),
    }
    go_constants = set(re.findall(r'^\t(?:ContractVersion|(?:Kind|Statement|Result|Evidence)\w+)\s*= "([^"]+)"$', independent_go, re.MULTILINE))
    if go_constants != independent_terms:
        errors.append(f"independent-control vocabulary drifted: {sorted(go_constants ^ independent_terms)}")
    if independent["frame"]["maximumBodyBytes"] != 65536 or "MaximumBodyBytes = 64 * 1024" not in independent_go:
        errors.append("independent-control frame bound drifted")
    independent_schema = json.loads(
        (ROOT / "contracts/simulation/schema/independent-control-scenario-v1.schema.json").read_text(encoding="utf-8")
    )
    if independent_schema["$defs"]["statement"]["properties"]["statementKind"]["enum"] != independent["statementKinds"]:
        errors.append("independent-control scenario schema drifted from the statement vocabulary")

    if errors:
        for error in errors:
            print(f"ERROR: {error}")
        return 1
    print("Contract drift check passed: Slice 1, Slice 4, Slice 5, and Slice 6 profiles, adapters, scenarios, plans, and shared identities agree.")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
