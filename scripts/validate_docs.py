#!/usr/bin/env python3
"""Validate the closed documentation baseline without dependencies."""

from __future__ import annotations

import json
import re
import sys
import xml.etree.ElementTree as element_tree
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
ADR_DIR = ROOT / "docs" / "adrs"
CLOSURE = ROOT / "docs" / "adr-closure.md"
README = ROOT / "README.md"
SIMULATION_BASELINE = ROOT / "docs" / "simulation.md"
SLICE_1_BACKLOG = ROOT / "docs" / "backlog" / "implementation-slice-1.md"
SLICE_2_BACKLOG = ROOT / "docs" / "backlog" / "implementation-slice-2-xray.md"
SLICE_4_BACKLOG = ROOT / "docs" / "backlog" / "implementation-slice-4-integrated-import-line.md"
SLICE_5_BACKLOG = ROOT / "docs" / "backlog" / "implementation-slice-5-postal-sorting.md"
SLICE_6_BACKLOG = ROOT / "docs" / "backlog" / "implementation-slice-6-independent-control.md"
SIMULATOR_QUEUE = ROOT / "docs" / "backlog" / "simulator-capability-queue.md"
ACCEPTED_ADR_NUMBERS = tuple(range(1, 48))
SIMULATION_ADR_NUMBERS = tuple(range(33, 47))
LINK_PATTERN = re.compile(r"\[[^]]*\]\(([^)]+)\)")
ADR_FILE_PATTERN = re.compile(r"^(?P<number>\d{4})-.+\.md$")
ADR_HEADING_PATTERN = re.compile(
    r"\A# ADR (?P<number>\d{4}): (?P<title>[^\n]+)\n"
)
ADR_STATUS_PATTERN = re.compile(
    r"^Status: Accepted \(\d{4}-\d{2}-\d{2}\)$", re.MULTILINE
)
INDEX_ENTRY_PATTERN = re.compile(
    r"^(?P<position>\d+)\. \[ADR (?P<number>\d{4})\]"
    r"\((?P<filename>[^)]+)\) — (?P<title>.+)\.$",
    re.MULTILINE,
)
CLOSURE_ADR_PATTERN = re.compile(
    r"\[ADR (?P<number>\d{4})\]\(adrs/(?P<filename>\d{4}-[^)]+\.md)\)"
)


def validate_manifest(errors: list[str]) -> None:
    try:
        with (ROOT / "global.json").open(encoding="utf-8") as stream:
            json.load(stream)
    except (OSError, json.JSONDecodeError) as error:
        errors.append(f"global.json: {error}")

    try:
        element_tree.parse(ROOT / "Directory.Build.props")
    except (OSError, element_tree.ParseError) as error:
        errors.append(f"Directory.Build.props: {error}")


def validate_links(errors: list[str]) -> None:
    for document in ROOT.rglob("*.md"):
        if document.relative_to(ROOT).parts[0] == "artifacts":
            continue
        text = document.read_text(encoding="utf-8")
        for target in LINK_PATTERN.findall(text):
            if target.startswith(("http://", "https://", "#")):
                continue
            path_text = target.split("#", 1)[0]
            if not (document.parent / path_text).resolve().exists():
                relative = document.relative_to(ROOT)
                errors.append(f"{relative}: missing link target {target}")


def validate_adrs(errors: list[str]) -> None:
    adr_files: list[Path] = []
    by_number: dict[int, list[Path]] = {}
    for path in sorted(ADR_DIR.glob("*.md")):
        if path.name == "index.md":
            continue
        match = ADR_FILE_PATTERN.fullmatch(path.name)
        if match is None:
            errors.append(f"{path.name}: invalid ADR filename")
            continue
        adr_files.append(path)
        number = int(match.group("number"))
        by_number.setdefault(number, []).append(path)

    index = (ADR_DIR / "index.md").read_text(encoding="utf-8")
    entries = list(INDEX_ENTRY_PATTERN.finditer(index))
    indexed_files = [entry.group("filename") for entry in entries]
    indexed_numbers = [int(entry.group("number")) for entry in entries]

    if len(indexed_files) != len(set(indexed_files)):
        errors.append("docs/adrs/index.md: duplicate ADR link")
    if len(indexed_numbers) != len(set(indexed_numbers)):
        errors.append("docs/adrs/index.md: duplicate ADR number")

    for expected_position, entry in enumerate(entries, start=1):
        position = int(entry.group("position"))
        if position != expected_position:
            errors.append(
                "docs/adrs/index.md: dependency position "
                f"{position} should be {expected_position}"
            )

    expected_numbers = set(ACCEPTED_ADR_NUMBERS)
    actual_numbers = set(by_number)
    for number in sorted(expected_numbers - actual_numbers):
        errors.append(f"missing accepted ADR {number:04d}")
    for number in sorted(actual_numbers - expected_numbers):
        errors.append(f"unexpected ADR outside closed baseline {number:04d}")
    for number in sorted(set(indexed_numbers) - expected_numbers):
        errors.append(f"docs/adrs/index.md: unexpected ADR {number:04d}")

    entry_by_number = {
        int(entry.group("number")): entry
        for entry in entries
        if indexed_numbers.count(int(entry.group("number"))) == 1
    }

    for number in ACCEPTED_ADR_NUMBERS:
        paths = by_number.get(number, [])
        if len(paths) > 1:
            names = ", ".join(path.name for path in paths)
            errors.append(f"duplicate ADR {number:04d}: {names}")
        if len(paths) != 1:
            continue

        path = paths[0]
        text = path.read_text(encoding="utf-8")
        heading = ADR_HEADING_PATTERN.match(text)
        if heading is None or int(heading.group("number")) != number:
            errors.append(f"{path.name}: heading does not match its number")
            heading_title = ""
        else:
            heading_title = heading.group("title")

        if ADR_STATUS_PATTERN.search(text) is None:
            errors.append(f"{path.name}: ADR is not accepted with a dated status")

        entry = entry_by_number.get(number)
        if entry is None:
            errors.append(f"{path.name}: not present in ADR index")
            continue
        if entry.group("filename") != path.name:
            errors.append(
                f"docs/adrs/index.md: ADR {number:04d} links "
                f"{entry.group('filename')} instead of {path.name}"
            )
        if normalize_title(entry.group("title")) != normalize_title(heading_title):
            errors.append(
                f"docs/adrs/index.md: ADR {number:04d} title does not match heading"
            )

    for indexed_file in indexed_files:
        if not (ADR_DIR / indexed_file).is_file():
            errors.append(f"docs/adrs/index.md: missing {indexed_file}")

    for path in adr_files:
        if path.name not in indexed_files:
            errors.append(f"{path.name}: ADR file is not indexed")


def validate_closure(errors: list[str]) -> None:
    text = CLOSURE.read_text(encoding="utf-8")
    entries = list(CLOSURE_ADR_PATTERN.finditer(text))
    closed_numbers = {int(entry.group("number")) for entry in entries}
    expected_numbers = set(ACCEPTED_ADR_NUMBERS)

    for number in sorted(expected_numbers - closed_numbers):
        errors.append(f"docs/adr-closure.md: ADR {number:04d} is not closed")

    for entry in entries:
        number = int(entry.group("number"))
        filename = entry.group("filename")
        if int(filename[:4]) != number:
            errors.append(
                f"docs/adr-closure.md: ADR {number:04d} links mismatched {filename}"
            )


def validate_simulation_baseline(errors: list[str]) -> None:
    text = SIMULATION_BASELINE.read_text(encoding="utf-8")
    if "Status: Accepted design baseline" not in text:
        errors.append("docs/simulation.md: baseline is not accepted")

    linked_numbers = {
        int(entry.group("number"))
        for entry in CLOSURE_ADR_PATTERN.finditer(text)
    }
    for number in SIMULATION_ADR_NUMBERS:
        if number not in linked_numbers:
            errors.append(
                f"docs/simulation.md: missing governing ADR {number:04d}"
            )

    readme = README.read_text(encoding="utf-8")
    if "[Simulation and emulation baseline](docs/simulation.md)" not in readme:
        errors.append("README.md: simulation baseline is not linked")

    gitignore = (ROOT / ".gitignore").read_text(encoding="utf-8").splitlines()
    if "artifacts/" not in gitignore:
        errors.append(".gitignore: simulation evidence directory is not ignored")


def validate_slice_1_backlog(errors: list[str]) -> None:
    try:
        text = SLICE_1_BACKLOG.read_text(encoding="utf-8")
    except OSError as error:
        errors.append(f"docs/backlog/implementation-slice-1.md: {error}")
        return

    required_text = (
        "Status:",
        "ADR 0040",
        "Gate S — Simulator ready",
        "python3 scripts/run_slice.py --slice 1",
        "artifacts/simulation/<SimulationRunId>/",
        "SIM-013 ModbusReconnectAndStaleState",
    )
    for required in required_text:
        if required not in text:
            errors.append(
                "docs/backlog/implementation-slice-1.md: "
                f"missing required contract text {required!r}"
            )

    implemented_paths = (
        "src/LineHandling.Runtime/LineHandling.Runtime.csproj",
        "src/LineHandling.Modbus/LineHandling.Modbus.csproj",
        "tests/LineHandlingChecks/LineHandlingChecks.csproj",
        "tests/Slice1Acceptance/Slice1Acceptance.csproj",
        "scenarios/slice/SIM-013-modbus-reconnect-stale-state.json",
        "deploy/slice1/compose.yaml",
        "scripts/run_slice.py",
        "scripts/slice_evidence.py",
    )
    for relative in implemented_paths:
        if not (ROOT / relative).is_file():
            errors.append(f"Slice 1 completion references missing {relative}")

    stale_claims = (
        "Center Runtime line-control implementation remains intentionally unstarted",
        "The command does not exist yet",
        "that command does not exist yet",
    )
    for document in (README, SIMULATION_BASELINE, SLICE_1_BACKLOG):
        document_text = document.read_text(encoding="utf-8")
        for stale in stale_claims:
            if stale in document_text:
                errors.append(f"{document.relative_to(ROOT)}: stale Slice 1 claim {stale!r}")

    if "Status: Complete — Gates C, S, R, and A closed" not in text:
        errors.append("docs/backlog/implementation-slice-1.md: Slice 1 is not marked complete")

    readme = README.read_text(encoding="utf-8")
    expected_link = (
        "[Implementation Slice 1 backlog]"
        "(docs/backlog/implementation-slice-1.md)"
    )
    if expected_link not in readme:
        errors.append("README.md: implementation Slice 1 backlog is not linked")

    try:
        queue_text = SIMULATOR_QUEUE.read_text(encoding="utf-8")
    except OSError as error:
        errors.append(f"docs/backlog/simulator-capability-queue.md: {error}")
        return

    for queue_id in ("SQ-001", "SQ-002", "SQ-003", "SQ-004", "SQ-005"):
        if queue_id not in queue_text:
            errors.append(
                "docs/backlog/simulator-capability-queue.md: "
                f"missing capability {queue_id}"
            )

    queue_link = (
        "[Simulator capability queue]"
        "(docs/backlog/simulator-capability-queue.md)"
    )
    if queue_link not in readme:
        errors.append("README.md: simulator capability queue is not linked")


def validate_slice_2_backlog(errors: list[str]) -> None:
    try:
        text = SLICE_2_BACKLOG.read_text(encoding="utf-8")
    except OSError as error:
        errors.append(f"docs/backlog/implementation-slice-2-xray.md: {error}")
        return

    for required in (
        "Status: Gates C, S, and R implemented; Gate A absorbed by Slice 4 Gate A",
        "ADR 0040",
        "SQ-001",
        "SQ-002",
        "python3 scripts/run_xray_simulator_gate.py",
        "artifacts/simulation/<SimulationRunId>/",
        "Gate A — absorbed by Slice 4 Gate A",
    ):
        if required not in text:
            errors.append(
                "docs/backlog/implementation-slice-2-xray.md: "
                f"missing required contract text {required!r}"
            )

    for relative in (
        "contracts/simulation/synthetic-xray-v1.json",
        "scenarios/xray/SIM-014-015-xray-boundaries.json",
        "scripts/run_xray_simulator_gate.py",
        "simulator/cmd/xrayd/main.go",
        "simulator/cmd/xray-probe/main.go",
        "simulator/cmd/matrixd/main.go",
        "simulator/cmd/matrix-probe/main.go",
        "src/Xray.Contracts/Xray.Contracts.csproj",
        "src/Xray.Runtime/Xray.Runtime.csproj",
        "src/Xray.Serial/Xray.Serial.csproj",
        "src/Xray.MatrixTcp/Xray.MatrixTcp.csproj",
        "tests/XrayChecks/XrayChecks.csproj",
    ):
        if not (ROOT / relative).is_file():
            errors.append(f"Slice 2 x-ray completion references missing {relative}")

    readme = README.read_text(encoding="utf-8")
    expected_link = (
        "[Implementation Slice 2 x-ray backlog]"
        "(docs/backlog/implementation-slice-2-xray.md)"
    )
    if expected_link not in readme:
        errors.append("README.md: implementation Slice 2 x-ray backlog is not linked")


def validate_slice_4_backlog(errors: list[str]) -> None:
    try:
        text = SLICE_4_BACKLOG.read_text(encoding="utf-8")
    except OSError as error:
        errors.append(f"docs/backlog/implementation-slice-4-integrated-import-line.md: {error}")
        return

    for required in (
        "ADR 0042",
        "ADR 0043",
        "Gate R1 — durability",
        "Gate R5 — host",
        "python3 scripts/run_slice.py --slice 4",
        "SIM-002",
        "SIM-007",
        "SIM-016",
        "SIM-014",
        "SIM-015",
        "artifacts/simulation/<SimulationRunId>/",
    ):
        if required not in text:
            errors.append(
                "docs/backlog/implementation-slice-4-integrated-import-line.md: "
                f"missing required contract text {required!r}"
            )

    for relative in (
        "contracts/simulation/synthetic-integrated-line-v2.json",
        "contracts/simulation/synthetic-xray-v2.json",
        "contracts/simulation/synthetic-registration-v1.json",
        "contracts/simulation/synthetic-customs-v1.json",
        "contracts/simulation/schema/slice4-scenario-v1.schema.json",
        "scenarios/slice4/SIM-002-collateral-inspection.json",
        "scenarios/slice4/SIM-007-xray-gap-hold.json",
        "scenarios/slice4/SIM-016-normal-release.json",
        "scenarios/slice4/SIM-016-crash-after-commit.json",
        "scenarios/slice4/SIM-016-crash-after-send.json",
        "scenarios/slice4/SIM-016-crash-before-downstream-sensor.json",
    ):
        if not (ROOT / relative).is_file():
            errors.append(f"Slice 4 contract references missing {relative}")

    readme = README.read_text(encoding="utf-8")
    expected_link = (
        "[Implementation Slice 4 integrated import line]"
        "(docs/backlog/implementation-slice-4-integrated-import-line.md)"
    )
    if expected_link not in readme:
        errors.append("README.md: implementation Slice 4 backlog is not linked")


def validate_slice_5_backlog(errors: list[str]) -> None:
    try:
        text = SLICE_5_BACKLOG.read_text(encoding="utf-8")
    except OSError as error:
        errors.append(f"docs/backlog/implementation-slice-5-postal-sorting.md: {error}")
        return

    for required in (
        "Status: Complete — Gates 0, C, S, R1–R4, and A are closed by execution-backed evidence",
        "ADR 0044",
        "ADR 0045",
        "Gate 0 — prerequisite truth",
        "Gate S — standalone peers",
        "Gate R4 — mailboxes and clear lifecycle",
        "python3 scripts/run_postal_simulator_gate.py",
        "python3 scripts/run_slice.py --slice 5",
        "SIM-001",
        "SIM-009",
        "SIM-011",
        "artifacts/simulation/<SimulationRunId>/",
        "SQ-005",
    ):
        if required not in text:
            errors.append(
                "docs/backlog/implementation-slice-5-postal-sorting.md: "
                f"missing required contract text {required!r}"
            )

    for relative in (
        "contracts/simulation/synthetic-postal-equipment-v1.json",
        "contracts/simulation/synthetic-integrated-postal-line-v3.json",
        "contracts/simulation/schema/slice5-acceptance-v1.schema.json",
        "contracts/postal/schema/postal-tcp-v1.schema.json",
        "contracts/postal/schema/sort-plan-v1.schema.json",
        "contracts/postal/golden/sort-plan-v1.json",
        "contracts/postal/fixtures/local-sort-plan-v1.json",
        "scenarios/slice5/slice5-acceptance-v1.json",
        "deploy/slice5/compose.yaml",
        "scripts/run_postal_simulator_gate.py",
        "scripts/run_slice5.py",
        "scripts/slice5_evidence.py",
        "simulator/cmd/postald/main.go",
        "simulator/cmd/postal-probe/main.go",
        "simulator/cmd/line-v3-probe/main.go",
        "src/PostalSorting.Contracts/PostalSorting.Contracts.csproj",
        "src/PostalSorting.Runtime/PostalSorting.Runtime.csproj",
        "src/PostalSorting.Tcp/PostalSorting.Tcp.csproj",
        "tests/PostalSortingChecks/PostalSortingChecks.csproj",
        "tests/Slice5Evidence/Slice5Evidence.csproj",
    ):
        if not (ROOT / relative).is_file():
            errors.append(f"Slice 5 completion references missing {relative}")

    readme = README.read_text(encoding="utf-8")
    expected_link = (
        "[Implementation Slice 5 physically confirmed postal sorting]"
        "(docs/backlog/implementation-slice-5-postal-sorting.md)"
    )
    if expected_link not in readme:
        errors.append("README.md: implementation Slice 5 backlog is not linked")

    queue = " ".join(SIMULATOR_QUEUE.read_text(encoding="utf-8").split())
    for required in (
        "Slice 4 Gate A is closed only by its repaired execution-backed evidence",
        "registration batch/read subset of `SQ-004`",
        "Postal Equipment v1 is the Slice 5 real-time boundary",
        "The whole `SQ-005` capability remains queued",
    ):
        if required not in queue:
            errors.append(
                "docs/backlog/simulator-capability-queue.md: "
                f"missing Slice 5 governance text {required!r}"
            )


def validate_slice_6_backlog(errors: list[str]) -> None:
    try:
        text = SLICE_6_BACKLOG.read_text(encoding="utf-8")
    except OSError as error:
        errors.append(f"docs/backlog/implementation-slice-6-independent-control.md: {error}")
        return

    for required in (
        "Status: Gates C and S closed; Gates R and A not started",
        "ADR 0026",
        "ADR 0027",
        "ADR 0040",
        "SQ-003",
        "SIM-017",
        "## Deferred `SQ-003` behaviour",
        "python3 scripts/run_independent_control_simulator_gate.py",
        "artifacts/simulation/<SimulationRunId>/",
    ):
        if required not in text:
            errors.append(
                "docs/backlog/implementation-slice-6-independent-control.md: "
                f"missing required contract text {required!r}"
            )

    for relative in (
        "contracts/simulation/synthetic-independent-control-v1.json",
        "contracts/simulation/schema/independent-control-scenario-v1.schema.json",
        "scenarios/independent-control/SIM-017-independent-control-boundary.json",
        "scripts/run_independent_control_simulator_gate.py",
        "simulator/cmd/independentcontrold/main.go",
        "simulator/cmd/independent-control-probe/main.go",
    ):
        if not (ROOT / relative).is_file():
            errors.append(f"Slice 6 Gate S references missing {relative}")

    readme = README.read_text(encoding="utf-8")
    expected_link = (
        "[Implementation Slice 6 independent control]"
        "(docs/backlog/implementation-slice-6-independent-control.md)"
    )
    if expected_link not in readme:
        errors.append("README.md: implementation Slice 6 backlog is not linked")


def normalize_title(title: str) -> str:
    return " ".join(title.split()).casefold()


def main() -> int:
    errors: list[str] = []
    validate_manifest(errors)
    validate_links(errors)
    validate_adrs(errors)
    validate_closure(errors)
    validate_simulation_baseline(errors)
    validate_slice_1_backlog(errors)
    validate_slice_2_backlog(errors)
    validate_slice_4_backlog(errors)
    validate_slice_5_backlog(errors)
    validate_slice_6_backlog(errors)

    if errors:
        for error in errors:
            print(f"ERROR: {error}")
        return 1

    first = ACCEPTED_ADR_NUMBERS[0]
    last = ACCEPTED_ADR_NUMBERS[-1]
    print(
        "Documentation baseline valid: "
        f"ADR {first:04d}-{last:04d} are accepted, indexed, and title-consistent."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
