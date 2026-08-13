#!/usr/bin/env python3
"""Package and validate already-calculated Slice 5 execution evidence."""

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


class Slice5EvidenceError(RuntimeError):
    pass


def write_bundle(
    bundle: Path,
    catalog_path: Path,
    observations_path: Path,
    run_id: str,
    lane: str,
    slice4_prerequisite: dict[str, object],
    postal_gate_prerequisite: dict[str, object],
    build: dict[str, object],
) -> None:
    catalog = read_json(catalog_path)
    observations = read_json(observations_path)
    validate_catalog(catalog)
    validate_observations(catalog, observations, lane)
    bundle.mkdir(parents=True, exist_ok=True)
    (bundle / "logs").mkdir(exist_ok=True)

    if lane == "test-only-transactional-port":
        scenario_outcomes = [
            {
                "scenarioId": execution["scenarioId"],
                "variantId": execution["variantId"],
                "projection": execution["observedProjection"],
            }
            for execution in observations["scenarios"]
        ]
        normal_projection = next(
            item["projection"]
            for item in scenario_outcomes
            if item["scenarioId"] == "SIM-001" and item["variantId"] == "planned-route"
        )
        timeline = virtual_timeline(run_id, observations)
        verdicts: dict[str, object] = {
            "simulationRunId": run_id,
            "scenarioVerdicts": [
                {
                    "scenarioId": execution["scenarioId"],
                    "variantId": execution["variantId"],
                    "verdicts": execution["verdicts"],
                }
                for execution in observations["scenarios"]
            ],
            "crashRecovery": observations["crashRecovery"],
            "globalVerdicts": observations["globalVerdicts"],
        }
        clock_mode = "virtual"
    elif lane == "compose-postgresql-and-protocol-peers":
        scenario_outcomes = [
            {
                "scenarioId": "SIM-001",
                "variantId": "planned-route",
                "projection": observations["projection"],
            }
        ]
        normal_projection = observations["projection"]
        timeline = compose_timeline(run_id, observations)
        verdicts = {
            "simulationRunId": run_id,
            "verdicts": observations["verdicts"],
        }
        clock_mode = "wall"
    else:
        raise Slice5EvidenceError(f"unsupported Slice 5 evidence lane: {lane}")

    write_timeline(bundle / "timeline.ndjson", timeline)
    manifest = {
        "simulationRunId": run_id,
        "scenarioId": "Slice5AcceptanceMatrix",
        "schemaVersion": catalog["schemaVersion"],
        "status": "pass",
        "evidenceModel": "execution-backed-slice5-v1",
        "evidenceLane": lane,
        "clockMode": clock_mode,
        "slice4Prerequisite": slice4_prerequisite,
        "postalGateSPrerequisite": postal_gate_prerequisite,
        "profiles": {
            "line": "synthetic-integrated-postal-line-v3",
            "postalEquipment": "synthetic-postal-equipment-v1",
            "xray": "synthetic-xray-v2",
        },
        "build": build,
        "projectedOutcome": normal_projection,
        "scenarioOutcomes": scenario_outcomes,
        "expectedArtifacts": [*REQUIRED, "logs/"],
        "experimentBoundary": {
            "claimed": [
                "released handoff admission into postal sorting",
                "postal recognition and pinned local sort-plan selection",
                "owner-fenced Postal TCP prepare and clear",
                "atomic Modbus v3 dispatch authorization and effect claim",
                "plant-correlated planned or exception physical confirmation",
                "post-dispatch retrieval-required control episodes",
            ],
            "notClaimed": [
                "SQ-005 bulk exchange",
                "EDI",
                "Independent Control",
                "retrieval execution",
                "dispatch or inter-centre custody",
                "production protocol compatibility or hardware safety",
            ],
        },
    }
    write_json(bundle / "run-manifest.json", manifest)
    write_json(bundle / "resolved-scenario.json", catalog)
    write_json(bundle / "invariants.json", verdicts)
    write_json(bundle / "metrics.json", {"simulationRunId": run_id, **observations["metrics"]})
    (bundle / "summary.md").write_text(
        summary(run_id, lane, normal_projection),
        encoding="utf-8",
    )
    validate_bundle(bundle)


def validate_bundle(bundle: Path) -> None:
    missing = [name for name in REQUIRED if not (bundle / name).is_file()]
    if missing:
        raise Slice5EvidenceError(f"missing Slice 5 evidence: {missing}")
    manifest = read_json(bundle / "run-manifest.json")
    catalog = read_json(bundle / "resolved-scenario.json")
    invariants = read_json(bundle / "invariants.json")
    metrics = read_json(bundle / "metrics.json")
    timeline = [
        json.loads(line)
        for line in (bundle / "timeline.ndjson").read_text(encoding="utf-8").splitlines()
        if line.strip()
    ]

    if manifest.get("status") != "pass" or manifest.get("evidenceModel") != "execution-backed-slice5-v1":
        raise Slice5EvidenceError("partial, declarative, or legacy Slice 5 evidence is not accepted")
    lane = manifest.get("evidenceLane")
    if lane not in {"test-only-transactional-port", "compose-postgresql-and-protocol-peers"}:
        raise Slice5EvidenceError("Slice 5 evidence lane is unknown")
    if not timeline or timeline[-1].get("kind") != "final_projection_observed":
        raise Slice5EvidenceError("observed final projection evidence is missing")
    sequences = [event.get("sequence") for event in timeline]
    if sequences != list(range(1, len(timeline) + 1)):
        raise Slice5EvidenceError("Slice 5 execution timeline is not strict and contiguous")
    if not any(event.get("kind") in {"PlannedRouteConfirmed", "ExceptionRouteConfirmed"} for event in timeline):
        raise Slice5EvidenceError("timeline contains no plant-backed physical confirmation")
    if timeline[-1].get("payload") != manifest.get("projectedOutcome"):
        raise Slice5EvidenceError("final timeline projection differs from the observed manifest projection")

    normal = next(
        scenario for scenario in catalog["scenarios"]
        if scenario["scenarioId"] == "SIM-001" and scenario["variantId"] == "planned-route"
    )
    if not matches_oracle(manifest["projectedOutcome"], normal["expectedProjection"]):
        raise Slice5EvidenceError("observed normal projection differs from its post-execution oracle")
    if lane == "test-only-transactional-port":
        if metrics.get("expectedProjectionReadAfterExecution") is not True or metrics.get("automaticExpectedInvariantPasses") != 0:
            raise Slice5EvidenceError("virtual evidence did not preserve oracle/verdict separation")
        all_verdicts = [
            verdict
            for scenario in invariants.get("scenarioVerdicts", [])
            for verdict in scenario.get("verdicts", [])
        ]
        all_verdicts.extend(invariants.get("crashRecovery", []))
        all_verdicts.extend(invariants.get("globalVerdicts", []))
        if metrics.get("scenarioCount") != 11 or metrics.get("crashPointCount") != 10:
            raise Slice5EvidenceError("virtual scenario or crash matrix is incomplete")
    else:
        all_verdicts = invariants.get("verdicts", [])
        if metrics.get("blindResendCount") != 0 or metrics.get("durableCaseRevision", 0) <= 0:
            raise Slice5EvidenceError("Compose evidence lacks durable no-blind-resend proof")
        if not any(event.get("component") == "center-runtime-postgresql" for event in timeline[:-1]):
            raise Slice5EvidenceError("Compose timeline was not read from PostgreSQL state/history")
    if not all_verdicts or any(verdict.get("status") != "pass" for verdict in all_verdicts):
        raise Slice5EvidenceError("one or more calculated Slice 5 invariant verdicts failed")

    build = manifest.get("build", {})
    required_provenance = {
        "gitCommit",
        "dirty",
        "sourceTreeDigest",
        "sourceFileCount",
        "profilesDigest",
        "schemasDigest",
        "containerImagesDigest",
        "toolchainDigest",
    }
    if required_provenance - build.keys() or len(build.get("sourceTreeDigest", "")) != 64:
        raise Slice5EvidenceError("Slice 5 source, profile, schema, image, or toolchain provenance is incomplete")
    for name in ("slice4Prerequisite", "postalGateSPrerequisite"):
        prerequisite = manifest.get(name, {})
        if prerequisite.get("status") != "pass" or len(prerequisite.get("manifestDigest", "")) != 64:
            raise Slice5EvidenceError(f"{name} is not a passing immutable prerequisite")
        if prerequisite.get("sourceTreeDigest") != build.get("sourceTreeDigest"):
            raise Slice5EvidenceError(f"{name} source tree differs from the Slice 5 gate")


def validate_catalog(catalog: dict[str, Any]) -> None:
    if catalog.get("schemaVersion") != 1 or catalog.get("profileId") != "synthetic-integrated-postal-line-v3":
        raise Slice5EvidenceError("Slice 5 scenario catalog profile or schema version is invalid")
    scenarios = catalog.get("scenarios", [])
    crash_points = catalog.get("crashPoints", [])
    if len(scenarios) != 11 or len(crash_points) != 10 or len(set(crash_points)) != 10:
        raise Slice5EvidenceError("Slice 5 scenario or crash matrix is incomplete")
    keys = {(item.get("scenarioId"), item.get("variantId")) for item in scenarios}
    if len(keys) != len(scenarios):
        raise Slice5EvidenceError("Slice 5 scenario identity is not unique")


def validate_observations(catalog: dict[str, Any], observations: dict[str, Any], lane: str) -> None:
    if lane == "test-only-transactional-port":
        required = {"evidenceModel", "scenarios", "crashRecovery", "globalVerdicts", "metrics"}
        if required - observations.keys() or observations.get("evidenceModel") != "execution-backed-test-transactional-port-v1":
            raise Slice5EvidenceError("virtual executor observations are incomplete or declarative")
        expected = {
            (scenario["scenarioId"], scenario["variantId"]): scenario["expectedProjection"]
            for scenario in catalog["scenarios"]
        }
        actual = {
            (execution.get("scenarioId"), execution.get("variantId")): execution
            for execution in observations["scenarios"]
        }
        if actual.keys() != expected.keys():
            raise Slice5EvidenceError("virtual executor did not run the complete scenario catalog")
        for key, oracle in expected.items():
            execution = actual[key]
            if not execution.get("timeline") or not execution.get("verdicts"):
                raise Slice5EvidenceError(f"virtual scenario {key} has no executed timeline or verdicts")
            if not matches_oracle(execution.get("observedProjection"), oracle):
                raise Slice5EvidenceError(f"virtual scenario {key} differs from its post-execution oracle")
    elif lane == "compose-postgresql-and-protocol-peers":
        required = {"projection", "timeline", "verdicts", "metrics"}
        if required - observations.keys() or not observations["timeline"] or not observations["verdicts"]:
            raise Slice5EvidenceError("Compose projection reader observations are incomplete")
    else:
        raise Slice5EvidenceError(f"unsupported Slice 5 evidence lane: {lane}")


def virtual_timeline(run_id: str, observations: dict[str, Any]) -> list[dict[str, Any]]:
    timeline: list[dict[str, Any]] = []
    normal_projection: dict[str, Any] | None = None
    for execution in observations["scenarios"]:
        for event in execution["timeline"]:
            timeline.append(
                {
                    "simulationRunId": run_id,
                    "sequence": len(timeline) + 1,
                    "scenarioId": execution["scenarioId"],
                    "variantId": execution["variantId"],
                    "scenarioSequence": event["sequence"],
                    "component": "postal-sorting-pure-core",
                    "kind": event["kind"],
                    "payload": event["payload"],
                }
            )
        if execution["scenarioId"] == "SIM-001" and execution["variantId"] == "planned-route":
            normal_projection = execution["observedProjection"]
    if normal_projection is None:
        raise Slice5EvidenceError("normal virtual projection is missing")
    timeline.append(
        {
            "simulationRunId": run_id,
            "sequence": len(timeline) + 1,
            "scenarioId": "SIM-001",
            "variantId": "planned-route",
            "component": "virtual-projection-reader",
            "kind": "final_projection_observed",
            "payload": normal_projection,
        }
    )
    return timeline


def compose_timeline(run_id: str, observations: dict[str, Any]) -> list[dict[str, Any]]:
    timeline = [
        {"simulationRunId": run_id, "sequence": index, **{key: value for key, value in event.items() if key != "sequence"}}
        for index, event in enumerate(observations["timeline"], start=1)
    ]
    timeline.append(
        {
            "simulationRunId": run_id,
            "sequence": len(timeline) + 1,
            "component": "postgresql-projection-reader",
            "kind": "final_projection_observed",
            "payload": observations["projection"],
        }
    )
    return timeline


def matches_oracle(observed: Any, oracle: Any) -> bool:
    if isinstance(oracle, dict):
        return isinstance(observed, dict) and all(
            key in observed and matches_oracle(observed[key], value)
            for key, value in oracle.items()
        )
    if isinstance(oracle, list):
        return isinstance(observed, list) and len(observed) == len(oracle) and all(
            matches_oracle(actual, expected)
            for actual, expected in zip(observed, oracle, strict=True)
        )
    return observed == oracle


def write_timeline(path: Path, timeline: list[dict[str, Any]]) -> None:
    with path.open("w", encoding="utf-8") as stream:
        for event in timeline:
            stream.write(json.dumps(event, sort_keys=True, separators=(",", ":")) + "\n")


def summary(run_id: str, lane: str, projection: dict[str, Any]) -> str:
    return (
        f"# Slice 5 evidence — {run_id}\n\n"
        f"Lane: `{lane}`. Observed physical outcome: `{projection['physicalOutcome']}`; "
        f"controller progress: `{projection['routeProgress']}`. Expected projections were used "
        "only as post-execution oracles.\n\n"
        "This evidence does not claim SQ-005 bulk exchange, EDI, Independent Control, "
        "retrieval execution, dispatch, inter-centre custody, production compatibility, or hardware safety.\n"
    )


def read_json(path: Path) -> dict[str, Any]:
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path: Path, value: Any) -> None:
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")
