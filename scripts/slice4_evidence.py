#!/usr/bin/env python3
"""Package and validate execution-backed Slice 4 evidence observations."""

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
    observations_path: Path,
    run_id: str,
    lane: str,
    prerequisite_run_id: str,
    prerequisite_manifest_digest: str,
    build: dict[str, object],
) -> None:
    scenario = read_json(scenario_path)
    observations = read_json(observations_path)
    validate_scenario(scenario)
    validate_observations(observations)
    bundle.mkdir(parents=True, exist_ok=True)
    (bundle / "logs").mkdir(exist_ok=True)

    timeline = []
    for event in observations["timeline"]:
        timeline.append({"simulationRunId": run_id, **event})
    final_sequence = max((event["sequence"] for event in timeline), default=0) + 1
    timeline.append(
        {
            "simulationRunId": run_id,
            "sequence": final_sequence,
            "simulationTimeMs": scenario["maxSimulationTimeMs"],
            "component": "center-runtime-projection-reader",
            "kind": "final_projection_observed",
            "messageId": f"{run_id}-projection",
            "transitId": None,
            "aggregateRevision": max(
                (event.get("aggregateRevision", 0) for event in observations["timeline"]),
                default=0,
            ),
            "payload": observations["projection"],
        }
    )
    with (bundle / "timeline.ndjson").open("w", encoding="utf-8") as stream:
        for event in timeline:
            stream.write(json.dumps(event, sort_keys=True, separators=(",", ":")) + "\n")

    manifest = {
        "simulationRunId": run_id,
        "scenarioId": scenario["scenarioId"],
        "variantId": scenario["variantId"],
        "schemaVersion": scenario["schemaVersion"],
        "evidenceModel": "execution-backed-v2",
        "evidenceLane": lane,
        "clockMode": "virtual" if lane == "test-only-transactional-port" else "wall",
        "slice2Prerequisite": {
            "scenarioIds": ["SIM-014", "SIM-015"],
            "simulationRunId": prerequisite_run_id,
            "manifestDigest": prerequisite_manifest_digest,
        },
        "profiles": scenario["profiles"],
        "build": build,
        "crashCutPoint": scenario.get("crashCutPoint"),
        "projectedOutcome": observations["projection"],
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
        {"simulationRunId": run_id, "verdicts": observations["verdicts"]},
    )
    write_json(
        bundle / "metrics.json",
        {"simulationRunId": run_id, **observations["metrics"]},
    )
    (bundle / "summary.md").write_text(
        summary(scenario, observations["projection"], run_id, lane),
        encoding="utf-8",
    )
    validate_bundle(bundle)


def validate_bundle(bundle: Path) -> None:
    missing = [name for name in REQUIRED if not (bundle / name).is_file()]
    if missing:
        raise Slice4EvidenceError(f"missing Slice 4 evidence: {missing}")
    manifest = read_json(bundle / "run-manifest.json")
    scenario = read_json(bundle / "resolved-scenario.json")
    invariants = read_json(bundle / "invariants.json")
    metrics = read_json(bundle / "metrics.json")
    timeline = [
        json.loads(line)
        for line in (bundle / "timeline.ndjson").read_text(encoding="utf-8").splitlines()
        if line.strip()
    ]

    if manifest.get("evidenceModel") != "execution-backed-v2":
        raise Slice4EvidenceError("declarative or legacy Slice 4 evidence is not accepted")
    if manifest["projectedOutcome"] != scenario["expectedProjection"]:
        raise Slice4EvidenceError("observed projection differs from the post-execution oracle")
    if not timeline or timeline[-1]["kind"] != "final_projection_observed":
        raise Slice4EvidenceError("observed final projection evidence is missing")
    if timeline[-1]["payload"] != manifest["projectedOutcome"]:
        raise Slice4EvidenceError("final timeline projection differs from the observed manifest projection")
    sequences = [event["sequence"] for event in timeline]
    if sequences != sorted(sequences) or len(sequences) != len(set(sequences)):
        raise Slice4EvidenceError("execution timeline sequence is not strict and unique")
    if not any(event["component"] == "center-runtime" for event in timeline[:-1]):
        raise Slice4EvidenceError("timeline contains no executed Center Runtime transition")
    if metrics.get("durableCommitCount", 0) <= 0:
        raise Slice4EvidenceError("test lane did not observe a transactional commit")

    verdicts = invariants.get("verdicts", [])
    if {item.get("name") for item in verdicts} != set(scenario["expectedInvariants"]):
        raise Slice4EvidenceError("calculated invariant matrix does not match the scenario vocabulary")
    if any(item.get("status") != "pass" for item in verdicts):
        failed = [item.get("name") for item in verdicts if item.get("status") != "pass"]
        raise Slice4EvidenceError(f"calculated Slice 4 invariants failed: {failed}")
    valid_sequences = set(sequences)
    if any(item.get("evidenceSequence") not in valid_sequences for item in verdicts):
        raise Slice4EvidenceError("an invariant verdict lacks an executed evidence sequence")

    prerequisite = manifest.get("slice2Prerequisite", {})
    if not prerequisite.get("simulationRunId") or len(prerequisite.get("manifestDigest", "")) != 64:
        raise Slice4EvidenceError("Slice 2 prerequisite manifest provenance is incomplete")
    build = manifest.get("build", {})
    required_provenance = {
        "gitCommit",
        "dirty",
        "sourceTreeDigest",
        "sourceFileCount",
        "profilesDigest",
        "schemasDigest",
        "toolchainDigest",
        "containerInputsDigest",
    }
    if required_provenance - build.keys() or len(build.get("sourceTreeDigest", "")) != 64:
        raise Slice4EvidenceError("source, profile, schema, image, or toolchain provenance is incomplete")

    confirmations = set(manifest["projectedOutcome"]["physicalConfirmations"])
    decision = manifest["projectedOutcome"]["dp2Decision"]
    expected = {
        "Release": "ReleasedHandoffConfirmed",
        "Inspection": "CustomsInspectionConfirmed",
        "Hold": "CustomsHoldConfirmed",
    }[decision]
    if expected not in confirmations:
        raise Slice4EvidenceError(f"{decision} lacks its independent physical confirmation")
    if not any(event["kind"] == expected for event in timeline):
        raise Slice4EvidenceError(f"{expected} was not emitted by the executed core")
    if decision != "Release" and any(
        "ReleasedHandoff" in item for item in manifest["projectedOutcome"]["outcomes"]
    ):
        raise Slice4EvidenceError("restrictive surface evidence contains a release physical outcome")


def validate_scenario(scenario: dict[str, Any]) -> None:
    required = {
        "scenarioId",
        "variantId",
        "schemaVersion",
        "profiles",
        "events",
        "handlingCases",
        "expectedProjection",
        "expectedInvariants",
    }
    if required - scenario.keys():
        raise Slice4EvidenceError("Slice 4 scenario is incomplete")
    if scenario["profiles"].get("xray") != "synthetic-xray-v2":
        raise Slice4EvidenceError("Slice 4 runtime scenario must use X-ray v2")
    ids = [event["messageId"] for event in scenario["events"]]
    if len(ids) != len(set(ids)):
        raise Slice4EvidenceError("scenario message IDs must be stable and unique")


def validate_observations(observations: dict[str, Any]) -> None:
    required = {"projection", "timeline", "verdicts", "metrics"}
    if required - observations.keys():
        raise Slice4EvidenceError("executor observations are incomplete")
    if not observations["timeline"]:
        raise Slice4EvidenceError("executor produced no observations")
    if not observations["verdicts"]:
        raise Slice4EvidenceError("executor produced no calculated invariant verdicts")


def summary(
    scenario: dict[str, Any],
    projection: dict[str, Any],
    run_id: str,
    lane: str,
) -> str:
    return (
        f"# Slice 4 evidence — {run_id}\n\n"
        f"Lane: `{lane}`. Scenario: `{scenario['scenarioId']}/{scenario['variantId']}`.\n\n"
        f"Observed DP2 surface decision: `{projection['dp2Decision']}`. Observed physical "
        f"confirmation: `{', '.join(projection['physicalConfirmations'])}`. The scenario's "
        "expected projection was used only as the final oracle after execution.\n\n"
        "This evidence does not claim Postal Sorting, EDI, Independent Control, production "
        "compatibility, X-ray mechanics/imaging, or hardware safety.\n"
    )


def read_json(path: Path) -> dict[str, Any]:
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path: Path, value: Any) -> None:
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")
