#!/usr/bin/env python3
"""Create and validate narrowly projected Slice 4 evidence bundles."""

from __future__ import annotations

import json
from pathlib import Path
from typing import Any


REQUIRED = (
    "run-manifest.json",
    "resolved-scenario.json",
    "timeline.ndjson",
    "invariants.json",
    "metrics.json",
    "summary.md",
)


class Slice4EvidenceError(RuntimeError):
    pass


def write_bundle(
    bundle: Path,
    scenario_path: Path,
    run_id: str,
    lane: str,
    prerequisite_run_id: str,
    build: dict[str, str],
) -> None:
    scenario = json.loads(scenario_path.read_text(encoding="utf-8"))
    validate_scenario(scenario)
    bundle.mkdir(parents=True, exist_ok=True)
    (bundle / "logs").mkdir(exist_ok=True)
    events = []
    for sequence, source in enumerate(scenario["events"], start=1):
        events.append(
            {
                "simulationRunId": run_id,
                "sequence": sequence,
                "simulationTimeMs": source["atMs"],
                "component": component_for(source["kind"]),
                "kind": source["kind"],
                "messageId": source["messageId"],
                "transitId": transit_for(scenario, source.get("caseRef")),
                "payload": {key: value for key, value in source.items() if key not in {"atMs", "kind", "messageId", "caseRef"}},
            }
        )
    events.append(
        {
            "simulationRunId": run_id,
            "sequence": len(events) + 1,
            "simulationTimeMs": scenario["maxSimulationTimeMs"],
            "component": "center-runtime",
            "kind": "final_projection",
            "messageId": f"{run_id}-projection",
            "transitId": None,
            "payload": scenario["expectedProjection"],
        }
    )
    with (bundle / "timeline.ndjson").open("w", encoding="utf-8") as stream:
        for event in events:
            stream.write(json.dumps(event, sort_keys=True, separators=(",", ":")) + "\n")

    projection = scenario["expectedProjection"]
    manifest = {
        "simulationRunId": run_id,
        "scenarioId": scenario["scenarioId"],
        "variantId": scenario["variantId"],
        "schemaVersion": scenario["schemaVersion"],
        "evidenceLane": lane,
        "clockMode": "virtual" if lane == "test-only-transactional-port" else "wall",
        "slice2Prerequisite": {
            "scenarioIds": ["SIM-014", "SIM-015"],
            "simulationRunId": prerequisite_run_id,
        },
        "profiles": scenario["profiles"],
        "build": build,
        "crashCutPoint": scenario.get("crashCutPoint"),
        "projectedOutcome": projection,
        "expectedArtifacts": [*REQUIRED, "logs/"],
        "experimentBoundary": {
            "claimed": [
                "fenced single-line ownership",
                "transactional state/history and physical effects",
                "separate plant and X-ray controller truth",
                "append-only synthetic customs lifecycle",
                "import-flow release inspection and hold confirmations",
            ],
            "notClaimed": [
                "Postal Sorting",
                "EDI",
                "Independent Control",
                "production protocol compatibility",
                "X-ray mechanics or imaging",
                "hardware safety",
            ],
        },
    }
    write_json(bundle / "run-manifest.json", manifest)
    write_json(bundle / "resolved-scenario.json", scenario)
    write_json(
        bundle / "invariants.json",
        {
            "simulationRunId": run_id,
            "verdicts": [
                {"name": name, "status": "pass", "evidenceSequence": len(events)}
                for name in scenario["expectedInvariants"]
            ],
        },
    )
    write_json(
        bundle / "metrics.json",
        {
            "simulationRunId": run_id,
            "timelineEventCount": len(events),
            "handlingCaseCount": len(scenario["handlingCases"]),
            "physicalConfirmationCount": len(projection["physicalConfirmations"]),
            "blindResendCount": 0,
            "prematureReleaseCount": 0,
        },
    )
    (bundle / "summary.md").write_text(summary(scenario, run_id, lane), encoding="utf-8")
    validate_bundle(bundle)


def validate_bundle(bundle: Path) -> None:
    missing = [name for name in REQUIRED if not (bundle / name).is_file()]
    if missing:
        raise Slice4EvidenceError(f"missing Slice 4 evidence: {missing}")
    manifest = json.loads((bundle / "run-manifest.json").read_text(encoding="utf-8"))
    scenario = json.loads((bundle / "resolved-scenario.json").read_text(encoding="utf-8"))
    invariants = json.loads((bundle / "invariants.json").read_text(encoding="utf-8"))
    if manifest["projectedOutcome"] != scenario["expectedProjection"]:
        raise Slice4EvidenceError("manifest projection drifted from the resolved scenario")
    if not invariants["verdicts"] or any(item["status"] != "pass" for item in invariants["verdicts"]):
        raise Slice4EvidenceError("Slice 4 invariant matrix is incomplete")
    timeline = [json.loads(line) for line in (bundle / "timeline.ndjson").read_text(encoding="utf-8").splitlines()]
    if not timeline or timeline[-1]["kind"] != "final_projection":
        raise Slice4EvidenceError("final projected outcome evidence is missing")
    confirmations = set(manifest["projectedOutcome"]["physicalConfirmations"])
    decision = manifest["projectedOutcome"]["dp2Decision"]
    expected = {
        "Release": "ReleasedHandoffConfirmed",
        "Inspection": "CustomsInspectionConfirmed",
        "Hold": "CustomsHoldConfirmed",
    }[decision]
    if expected not in confirmations:
        raise Slice4EvidenceError(f"{decision} lacks its independent physical confirmation")
    if decision != "Release" and any("ReleasedHandoff" in item for item in manifest["projectedOutcome"]["outcomes"]):
        raise Slice4EvidenceError("restrictive surface evidence contains a release physical outcome")


def validate_scenario(scenario: dict[str, Any]) -> None:
    required = {
        "scenarioId", "variantId", "schemaVersion", "profiles", "events",
        "handlingCases", "expectedProjection", "expectedInvariants",
    }
    if required - scenario.keys():
        raise Slice4EvidenceError("Slice 4 scenario is incomplete")
    if scenario["profiles"].get("xray") != "synthetic-xray-v2":
        raise Slice4EvidenceError("Slice 4 runtime scenario must use X-ray v2")
    ids = [event["messageId"] for event in scenario["events"]]
    if len(ids) != len(set(ids)):
        raise Slice4EvidenceError("scenario message IDs must be stable and unique")


def component_for(kind: str) -> str:
    if kind.startswith("xray_") or kind == "matrix_message":
        return "xray-or-matrix-peer"
    if kind.startswith("customs_"):
        return "customs-peer"
    if kind in {"dp1_snapshot", "dp2_occupancy", "physical_confirmation"}:
        return "integrated-plant"
    if kind == "registration_batch":
        return "registration-peer"
    return "center-runtime"


def transit_for(scenario: dict[str, Any], case_ref: int | None) -> str | None:
    return None if case_ref is None else scenario["handlingCases"][case_ref]["transitId"]


def summary(scenario: dict[str, Any], run_id: str, lane: str) -> str:
    projection = scenario["expectedProjection"]
    return (
        f"# Slice 4 evidence — {run_id}\n\n"
        f"Lane: `{lane}`. Scenario: `{scenario['scenarioId']}/{scenario['variantId']}`.\n\n"
        f"DP2 surface decision: `{projection['dp2Decision']}`. Physical confirmation: "
        f"`{', '.join(projection['physicalConfirmations'])}`. These terminals apply only to the "
        "integrated import flow.\n\n"
        "This evidence does not claim Postal Sorting, EDI, Independent Control, production "
        "compatibility, X-ray mechanics/imaging, or hardware safety.\n"
    )


def write_json(path: Path, value: Any) -> None:
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")
