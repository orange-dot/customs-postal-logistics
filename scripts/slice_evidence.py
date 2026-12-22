#!/usr/bin/env python3
"""Finalize and validate strict Slice 1 integration evidence bundles."""

from __future__ import annotations

import argparse
import json
from collections import Counter
from datetime import UTC, datetime
from pathlib import Path
from typing import Any, Iterable


ROOT = Path(__file__).resolve().parents[1]
EXPECTED_INVARIANTS = (
    "acknowledgement_is_not_confirmation",
    "rejected_write_has_no_physical_effect",
    "stale_state_blocks_confirmation",
    "disconnect_blocks_confirmation",
    "restart_requires_reconciliation",
    "fresh_correlated_exit_confirms",
)
COMPONENT_ORDER = {
    "scenario-coordinator": 0,
    "conveyor-plant": 1,
    "center-runtime": 2,
}
REQUIRED_FILES = (
    "run-manifest.json",
    "resolved-scenario.json",
    "timeline.ndjson",
    "invariants.json",
    "metrics.json",
    "summary.md",
)
EXPECTED_EVENT_KEYS = {
    "simulationRunId",
    "sequence",
    "componentSequence",
    "simulationTimeMs",
    "sourceTime",
    "receivedTime",
    "component",
    "kind",
    "correlationId",
    "transitId",
    "modelVersion",
    "profileVersion",
    "payload",
}


class EvidenceError(RuntimeError):
    pass


def parse_time(value: str) -> datetime:
    return datetime.fromisoformat(value.replace("Z", "+00:00")).astimezone(UTC)


def read_component_events(bundle: Path, run_id: str) -> list[dict[str, Any]]:
    events: list[dict[str, Any]] = []
    for path in sorted((bundle / "components").glob("*/timeline.ndjson")):
        for line_number, line in enumerate(path.read_text(encoding="utf-8").splitlines(), start=1):
            try:
                event = json.loads(line)
            except json.JSONDecodeError as error:
                raise EvidenceError(f"{path}:{line_number}: {error}") from error
            if event.get("simulationRunId") != run_id:
                raise EvidenceError(f"{path}:{line_number}: mixed simulationRunId")
            component = event.get("component")
            if component not in COMPONENT_ORDER:
                raise EvidenceError(f"{path}:{line_number}: unknown component {component!r}")
            component_sequence = event.get("componentSequence", event.get("sequence"))
            if not isinstance(component_sequence, int) or component_sequence < 1:
                raise EvidenceError(f"{path}:{line_number}: invalid component sequence")
            events.append(
                {
                    "simulationRunId": run_id,
                    "componentSequence": component_sequence,
                    "simulationTimeMs": event.get("simulationTimeMs"),
                    "sourceTime": event.get("sourceTime"),
                    "receivedTime": event.get("receivedTime"),
                    "component": component,
                    "kind": event.get("kind"),
                    "correlationId": event.get("correlationId"),
                    "transitId": event.get("transitId"),
                    "modelVersion": event.get("modelVersion"),
                    "profileVersion": event.get("profileVersion"),
                    "payload": event.get("payload", {}),
                }
            )
    if not events:
        raise EvidenceError("no component timeline events found")
    if set(event["component"] for event in events) != set(COMPONENT_ORDER):
        raise EvidenceError("bundle does not contain all three attributed components")
    return events


def normalize_events(events: list[dict[str, Any]], clock_mode: str) -> list[dict[str, Any]]:
    for event in events:
        if not isinstance(event["sourceTime"], str) or not isinstance(event["receivedTime"], str):
            raise EvidenceError("event timestamp is missing")
        if not isinstance(event["kind"], str) or not event["kind"]:
            raise EvidenceError("event kind is missing")
        if not isinstance(event["correlationId"], str) or not event["correlationId"]:
            raise EvidenceError("event correlation is missing")
        if not isinstance(event["payload"], dict):
            raise EvidenceError("event payload must be an object")
        parse_time(event["sourceTime"])
        parse_time(event["receivedTime"])

    key_name = "sourceTime" if clock_mode == "virtual" else "receivedTime"
    events.sort(
        key=lambda event: (
            parse_time(event[key_name]),
            COMPONENT_ORDER[event["component"]],
            event["componentSequence"],
        )
    )
    epoch = parse_time(events[0]["sourceTime"])
    for sequence, event in enumerate(events, start=1):
        event["sequence"] = sequence
        if clock_mode == "virtual":
            event["simulationTimeMs"] = int(
                (parse_time(event["sourceTime"]) - epoch).total_seconds() * 1000
            )
        elif not isinstance(event["simulationTimeMs"], int):
            event["simulationTimeMs"] = None
    return events


def matching(events: Iterable[dict[str, Any]], kind: str) -> list[dict[str, Any]]:
    return [event for event in events if event["kind"] == kind]


def event_time(event: dict[str, Any]) -> datetime:
    return parse_time(event["sourceTime"])


def between(
    events: Iterable[dict[str, Any]],
    start: dict[str, Any],
    end: dict[str, Any],
    kind: str,
) -> list[dict[str, Any]]:
    return [
        event
        for event in events
        if event["kind"] == kind and event_time(start) <= event_time(event) <= event_time(end)
    ]


def fault_edges(events: list[dict[str, Any]], fault_kind: str) -> tuple[dict[str, Any], dict[str, Any]]:
    candidates = [
        event
        for event in matching(events, "fault_changed")
        if event["payload"].get("kind") == fault_kind
    ]
    active = next((event for event in candidates if event["payload"].get("active") is True), None)
    cleared = next((event for event in candidates if event["payload"].get("active") is False), None)
    if active is None or cleared is None:
        raise EvidenceError(f"missing bounded {fault_kind} fault edges")
    return active, cleared


def verdicts(events: list[dict[str, Any]]) -> list[dict[str, Any]]:
    confirmations = matching(events, "physical_confirmation_emitted")
    acknowledgements = matching(events, "protocol_write_accepted")
    rejected_start, rejected_end = fault_edges(events, "rejected_write")
    stale_start, stale_end = fault_edges(events, "stale_read")
    disconnects = [
        event
        for event in matching(events, "connection_state_changed")
        if event["payload"].get("connected") is False
    ]
    reconnects = [
        event
        for event in matching(events, "connection_state_changed")
        if event["payload"].get("connected") is True
    ]
    restarts = matching(events, "plant_restarted")
    exit_edges = [
        event
        for event in matching(events, "sensor_edge")
        if event["payload"].get("sensor") == "exit" and event["payload"].get("active") is True
    ]
    fresh_reads = [
        event
        for event in matching(events, "field_observed")
        if event["payload"].get("quality") == "fresh"
    ]

    if not disconnects or not reconnects or not restarts:
        raise EvidenceError("disconnect, reconnect, or restart evidence is missing")
    disconnect = disconnects[0]
    reconnect = next(
        (event for event in reconnects if event_time(event) >= event_time(disconnect)),
        None,
    )
    if reconnect is None:
        raise EvidenceError("reconnect does not follow disconnect")
    restart = restarts[0]
    reconciliation = next(
        (
            event
            for event in matching(events, "reconciliation_started")
            if event_time(event) >= event_time(restart)
        ),
        None,
    )
    final_confirmation = next(
        (event for event in confirmations if event.get("transitId") == "transit-final"),
        None,
    )
    final_exit = next(
        (
            event
            for event in exit_edges
            if final_confirmation is not None and event_time(event) <= event_time(final_confirmation)
        ),
        None,
    )
    fresh_before_final = next(
        (
            event
            for event in reversed(fresh_reads)
            if final_confirmation is not None and event_time(event) <= event_time(final_confirmation)
        ),
        None,
    )

    checks = [
        (
            EXPECTED_INVARIANTS[0],
            bool(acknowledgements) and len(confirmations) == 1 and
            event_time(acknowledgements[0]) < event_time(confirmations[0]),
            [acknowledgements[0] if acknowledgements else None, confirmations[0] if confirmations else None],
            "Protocol acknowledgements precede but never substitute for the sole physical confirmation.",
        ),
        (
            EXPECTED_INVARIANTS[1],
            bool(matching(events, "write_rejected")) and
            not between(events, rejected_start, rejected_end, "physical_confirmation_emitted"),
            [rejected_start, rejected_end, *(matching(events, "write_rejected")[:1])],
            "The rejected motor write produced no physical confirmation while the fault was active.",
        ),
        (
            EXPECTED_INVARIANTS[2],
            bool(matching(events, "stale_read_returned")) and
            not between(events, stale_start, stale_end, "physical_confirmation_emitted"),
            [stale_start, stale_end, *(matching(events, "stale_read_returned")[:1])],
            "Stale observations were explicit and produced no confirmation.",
        ),
        (
            EXPECTED_INVARIANTS[3],
            not between(events, disconnect, reconnect, "physical_confirmation_emitted"),
            [disconnect, reconnect],
            "The disconnected interval produced no physical confirmation.",
        ),
        (
            EXPECTED_INVARIANTS[4],
            reconciliation is not None and (
                final_confirmation is None or event_time(reconciliation) < event_time(final_confirmation)
            ),
            [restart, reconciliation],
            "A plant restart was observed by Center Runtime and entered reconciliation before confirmation.",
        ),
        (
            EXPECTED_INVARIANTS[5],
            len(confirmations) == 1 and final_confirmation is not None and
            final_exit is not None and fresh_before_final is not None and
            event_time(restart) < event_time(final_exit) <= event_time(final_confirmation),
            [restart, fresh_before_final, final_exit, final_confirmation],
            "Only the final transit received confirmation, after fresh state and an active exit sensor edge.",
        ),
    ]

    result: list[dict[str, Any]] = []
    for name, passed, evidence, detail in checks:
        references = sorted(
            {event["sequence"] for event in evidence if event is not None}
        )
        result.append(
            {
                "name": name,
                "status": "pass" if passed else "fail",
                "evidenceSequences": references,
                "detail": detail,
            }
        )
    return result


def write_json(path: Path, value: Any) -> None:
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")


def finalize_bundle(
    bundle: Path,
    scenario_path: Path,
    run_id: str,
    lane: str,
    clock_mode: str,
    build: dict[str, str],
    execution_profile: str | None = None,
) -> None:
    bundle.mkdir(parents=True, exist_ok=True)
    (bundle / "logs").mkdir(exist_ok=True)
    scenario = json.loads(scenario_path.read_text(encoding="utf-8"))
    if scenario.get("scenarioId") != "SIM-013":
        raise EvidenceError("resolved scenario is not SIM-013")
    events = normalize_events(read_component_events(bundle, run_id), clock_mode)
    with (bundle / "timeline.ndjson").open("w", encoding="utf-8") as stream:
        for event in events:
            stream.write(json.dumps(event, sort_keys=True, separators=(",", ":")) + "\n")

    results = verdicts(events)
    write_json(bundle / "resolved-scenario.json", scenario)
    write_json(
        bundle / "run-manifest.json",
        {
            "simulationRunId": run_id,
            "scenarioId": "SIM-013",
            "scenarioVersion": "1",
            "profileId": "synthetic-conveyor-v1",
            "modelVersion": "line-control-v1+plant-v1",
            "seed": scenario["seed"],
            "executionProfile": execution_profile or ("in-process" if clock_mode == "virtual" else "docker-centre"),
            "clockMode": clock_mode,
            "evidenceLane": lane,
            "startedAt": events[0]["sourceTime"],
            "build": build,
            "experimentBoundary": {
                "systemUnderTest": "real Center Runtime Line Handling module and its single line-state owner",
                "simulatedDependency": "synthetic Conveyor Plant Simulator",
                "claimed": [
                    "line sequencing",
                    "Modbus connection-state handling",
                    "requested-versus-observed state",
                    "restart reconciliation",
                    "truthful physical confirmation",
                ],
                "notClaimed": [
                    "production equipment compatibility",
                    "customs or postal authority",
                    "hardware safety certification",
                    "production throughput",
                ],
            },
            "expectedArtifacts": [*REQUIRED_FILES, "logs/", "components/"],
        },
    )
    write_json(bundle / "invariants.json", {"simulationRunId": run_id, "verdicts": results})
    counts = Counter(event["kind"] for event in events)
    write_json(
        bundle / "metrics.json",
        {
            "simulationRunId": run_id,
            "timelineEventCount": len(events),
            "eventCounts": dict(sorted(counts.items())),
            "componentEventCounts": dict(
                sorted(Counter(event["component"] for event in events).items())
            ),
            "confirmationCount": len(matching(events, "physical_confirmation_emitted")),
        },
    )
    passed = all(result["status"] == "pass" for result in results)
    (bundle / "summary.md").write_text(
        f"""# Slice 1 Evidence Summary

## Intended baseline

SIM-013 exercises the real Center Runtime line owner against the public synthetic conveyor contract.

## Latest result

- Run: {run_id}
- Lane: {lane}
- Clock: {clock_mode}
- Verdict: {'pass' if passed else 'fail'}
- Timeline events: {len(events)}

## Remaining unknowns

Production register maps, electrical and conveyor timing, durable recovery beyond the Slice 1 snapshot, hardware safety certification, and production throughput remain unclaimed.
""",
        encoding="utf-8",
    )
    validate_bundle(bundle)


def validate_bundle(bundle: Path) -> None:
    for name in REQUIRED_FILES:
        path = bundle / name
        if not path.is_file() or path.stat().st_size == 0:
            raise EvidenceError(f"required artifact {name} is missing or empty")
    if not (bundle / "logs").is_dir() or not (bundle / "components").is_dir():
        raise EvidenceError("logs or components directory is missing")

    manifest = json.loads((bundle / "run-manifest.json").read_text(encoding="utf-8"))
    run_id = manifest.get("simulationRunId")
    if not isinstance(run_id, str) or not run_id:
        raise EvidenceError("manifest run ID is missing")
    scenario = json.loads((bundle / "resolved-scenario.json").read_text(encoding="utf-8"))
    if scenario.get("scenarioId") != "SIM-013" or tuple(scenario.get("expectedInvariants", ())) != EXPECTED_INVARIANTS:
        raise EvidenceError("resolved scenario has drifted")

    event_schema = json.loads(
        (ROOT / "contracts/simulation/schema/slice-evidence-event-v1.schema.json").read_text(
            encoding="utf-8"
        )
    )
    allowed_kinds = set(event_schema["properties"]["kind"]["enum"])
    events: list[dict[str, Any]] = []
    for sequence, line in enumerate((bundle / "timeline.ndjson").read_text(encoding="utf-8").splitlines(), start=1):
        event = json.loads(line)
        if set(event) != EXPECTED_EVENT_KEYS:
            raise EvidenceError("timeline event keys do not match the strict event contract")
        if event.get("simulationRunId") != run_id or event.get("sequence") != sequence:
            raise EvidenceError("timeline sequence or run attribution is invalid")
        if event.get("component") not in COMPONENT_ORDER:
            raise EvidenceError("timeline component is invalid")
        if not isinstance(event.get("componentSequence"), int) or event["componentSequence"] < 1:
            raise EvidenceError("timeline component sequence is invalid")
        if not isinstance(event.get("payload"), dict):
            raise EvidenceError("timeline payload is invalid")
        if event.get("kind") not in allowed_kinds:
            raise EvidenceError("timeline event kind is invalid")
        if not isinstance(event.get("correlationId"), str) or not event["correlationId"]:
            raise EvidenceError("timeline correlation is invalid")
        if event.get("transitId") is not None and not isinstance(event["transitId"], str):
            raise EvidenceError("timeline transit attribution is invalid")
        if not isinstance(event.get("modelVersion"), str) or not event["modelVersion"]:
            raise EvidenceError("timeline model version is invalid")
        if event.get("profileVersion") != "synthetic-conveyor-v1":
            raise EvidenceError("timeline profile version is invalid")
        if event.get("simulationTimeMs") is not None and (
            not isinstance(event["simulationTimeMs"], int) or event["simulationTimeMs"] < 0
        ):
            raise EvidenceError("timeline simulation time is invalid")
        parse_time(event["sourceTime"])
        parse_time(event["receivedTime"])
        events.append(event)
    if not events:
        raise EvidenceError("timeline is empty")

    predicted = [
        event
        for event in events
        if event["component"] == "center-runtime" and
        event["kind"] == "line_state_changed" and
        event["correlationId"] == "sim-013-final" and
        event["payload"].get("state") == "executing"
    ]
    if not predicted or not any(event["payload"].get("progress") == "tracking" for event in predicted):
        raise EvidenceError("final movement predicted-state evidence is missing")

    invariant_file = json.loads((bundle / "invariants.json").read_text(encoding="utf-8"))
    if invariant_file.get("simulationRunId") != run_id:
        raise EvidenceError("invariants contain a mixed run ID")
    results = invariant_file.get("verdicts")
    if not isinstance(results, list) or tuple(result.get("name") for result in results) != EXPECTED_INVARIANTS:
        raise EvidenceError("invariant vocabulary is incomplete or reordered")
    valid_sequences = set(range(1, len(events) + 1))
    for result in results:
        if result.get("status") != "pass":
            raise EvidenceError(f"invariant {result.get('name')} did not pass")
        references = result.get("evidenceSequences")
        if not references or any(reference not in valid_sequences for reference in references):
            raise EvidenceError(f"invariant {result.get('name')} has invalid evidence references")

    summary = (bundle / "summary.md").read_text(encoding="utf-8")
    for heading in ("## Intended baseline", "## Latest result", "## Remaining unknowns"):
        if heading not in summary:
            raise EvidenceError(f"summary is missing {heading}")


def main() -> int:
    parser = argparse.ArgumentParser()
    parser.add_argument("bundle", type=Path)
    args = parser.parse_args()
    try:
        validate_bundle(args.bundle)
    except (EvidenceError, OSError, ValueError, json.JSONDecodeError) as error:
        print(f"ERROR: {error}")
        return 1
    print(f"Slice 1 evidence valid: {args.bundle}")
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
