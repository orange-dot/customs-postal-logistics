#!/usr/bin/env python3
"""Run a canonical implementation-slice acceptance gate."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import subprocess
import sys
import tempfile
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from slice_evidence import EvidenceError, finalize_bundle, validate_bundle


ROOT = Path(__file__).resolve().parents[1]
SCENARIO = ROOT / "scenarios/slice/SIM-013-modbus-reconnect-stale-state.json"
COMPOSE = ROOT / "deploy/slice1/compose.yaml"
PROFILE = ROOT / "contracts/simulation/synthetic-conveyor-v1.json"


class SliceFailure(RuntimeError):
    pass


def main() -> int:
    parser = argparse.ArgumentParser(description="Execute a canonical implementation-slice acceptance gate.")
    parser.add_argument("--slice", type=int, required=True)
    parser.add_argument("--skip-docker", action="store_true")
    parser.add_argument(
        "--go",
        default=os.environ.get("SIMULATOR_GO", shutil.which("go")),
        help="path to Go 1.26.5; when omitted, extract the cached toolchain with Podman",
    )
    args = parser.parse_args()
    if args.slice == 4:
        from run_slice4 import main as run_slice4

        slice4_args = ["--go", args.go] if args.go else []
        if args.skip_docker:
            slice4_args.append("--skip-compose")
        return run_slice4(slice4_args)
    if args.slice == 5:
        from run_slice5 import main as run_slice5

        slice5_args = ["--go", args.go] if args.go else []
        if args.skip_docker:
            slice5_args.append("--skip-compose")
        return run_slice5(slice5_args)
    if args.slice != 1:
        parser.error("only --slice 1, --slice 4, and --slice 5 are implemented")

    gate_id = "slice1-gate-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    gate_dir = ROOT / "artifacts" / "slice1-gate" / gate_id
    gate_dir.mkdir(parents=True)
    print(f"gate={gate_id}")
    print(f"artifacts={gate_dir}")
    environment = os.environ.copy()
    environment.update(
        {
            "GOCACHE": str(ROOT / "artifacts/.cache/go-build"),
            "CCACHE_DIR": str(ROOT / "artifacts/.cache/ccache"),
            "CC": "/usr/bin/gcc",
        }
    )
    go = ""
    temporary_toolchain: tempfile.TemporaryDirectory[str] | None = None
    runs: list[Path] = []
    try:
        go, temporary_toolchain = resolve_go_toolchain(args.go)
        environment["SIMULATOR_GO"] = go
        run_foundation_checks(go, environment, gate_dir)
        first = run_virtual(gate_id, gate_dir, "a", environment)
        second = run_virtual(gate_id, gate_dir, "b", environment)
        runs.extend((first, second))
        first_digest = normalized_digest(first / "timeline.ndjson")
        second_digest = normalized_digest(second / "timeline.ndjson")
        if first_digest != second_digest:
            raise SliceFailure(f"virtual replay drift: {first_digest} != {second_digest}")
        print(f"stable virtual replay digest={first_digest}")

        docker_run: Path | None = None
        if not args.skip_docker:
            docker_run = run_podman(gate_id, gate_dir, environment, go)
            runs.append(docker_run)
            compare_domain_outcomes(second, docker_run)

        status = "pass" if docker_run is not None else "partial"
        write_gate_summary(gate_dir, gate_id, status, runs)
        if status == "partial":
            print("virtual SIM-013 passed; Docker lane was skipped, so Gate A remains open")
            return 0
        print(f"SLICE 1 PASS gate={gate_id}")
        return 0
    except (SliceFailure, EvidenceError, OSError, ValueError, subprocess.SubprocessError) as error:
        write_gate_summary(gate_dir, gate_id, "fail", runs, str(error))
        print(f"SLICE 1 FAIL: {error}", file=sys.stderr)
        return 1
    finally:
        if temporary_toolchain is not None:
            temporary_toolchain.cleanup()


def run_foundation_checks(
    go: str,
    environment: dict[str, str],
    gate_dir: Path,
) -> None:
    version_log = gate_dir / "logs/go-version.log"
    run_command([go, "env", "GOVERSION"], ROOT / "simulator", environment, version_log)
    if version_log.read_text(encoding="utf-8").strip() != "go1.26.5":
        raise SliceFailure("Slice 1 gate requires the pinned Go 1.26.5 toolchain")

    commands = [
        ([sys.executable, "scripts/validate_docs.py"], ROOT),
        ([sys.executable, "scripts/check_public_safety.py"], ROOT),
        ([sys.executable, "scripts/check_contract_drift.py"], ROOT),
        (["dotnet", "build", "CustomsPostalLogistics.sln", "-m:1"], ROOT),
        (["dotnet", "run", "--project", "tests/ArchitectureChecks/ArchitectureChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/LineHandlingChecks/LineHandlingChecks.csproj", "--no-build"], ROOT),
        ([go, "test", "./..."], ROOT / "simulator"),
        ([go, "test", "-race", "./..."], ROOT / "simulator"),
        ([go, "vet", "./..."], ROOT / "simulator"),
    ]
    for index, (command, directory) in enumerate(commands, start=1):
        run_command(
            command,
            directory,
            environment,
            gate_dir / "logs" / f"foundation-{index:02d}.log",
            timeout=180,
        )

    isolation_environment = environment | {"CPL_ENVIRONMENT": "production"}
    log = gate_dir / "logs" / "production-isolation.log"
    result = run_command_unchecked(
        ["dotnet", "run", "--project", "src/CenterRuntime.Host/CenterRuntime.Host.csproj", "--no-build"],
        ROOT,
        isolation_environment,
        log,
        timeout=30,
    )
    output = log.read_text(encoding="utf-8")
    if result.returncode == 0 or "rejects the synthetic profile" not in output:
        raise SliceFailure("Center Runtime production isolation did not fail closed")

    lab_root = find_lab_root(ROOT)
    sanitizer = lab_root / "plugins/public-sanitizer/scripts/scan_public_sanitizer.py"
    run_command(
        [sys.executable, str(sanitizer), "--repo", "workspace/product/customs-postal-logistics"],
        lab_root,
        environment,
        gate_dir / "logs/lab-public-sanitizer.log",
    )


def run_virtual(
    gate_id: str,
    gate_dir: Path,
    repeat: str,
    environment: dict[str, str],
) -> Path:
    run_id = f"{gate_id}-sim-013-virtual-{repeat}"
    bundle = ROOT / "artifacts/simulation" / run_id
    bundle.mkdir(parents=True)
    log = bundle / "logs/coordinator.log"
    run_command(
        [
            "dotnet",
            "run",
            "--project",
            "tests/Slice1Acceptance/Slice1Acceptance.csproj",
            "--no-build",
            "--",
            "--mode",
            "virtual",
            "--scenario",
            str(SCENARIO),
            "--artifacts",
            str(bundle),
            "--run-id",
            run_id,
        ],
        ROOT,
        environment,
        log,
    )
    finalize_bundle(
        bundle,
        SCENARIO,
        run_id,
        "deterministic-virtual",
        "virtual",
        build_versions(environment, environment["SIMULATOR_GO"]),
    )
    validate_bundle(bundle)
    print(f"virtual run={run_id}")
    return bundle


def run_podman(
    gate_id: str,
    gate_dir: Path,
    environment: dict[str, str],
    go: str,
) -> Path:
    run_id = f"{gate_id}-sim-013-docker"
    bundle = ROOT / "artifacts/simulation" / run_id
    bundle.mkdir(parents=True)
    bundle.chmod(0o777)
    for component in ("plant", "center", "coordinator"):
        component_directory = bundle / "components" / component
        component_directory.mkdir(parents=True, exist_ok=True)
        component_directory.chmod(0o777)
    plant_scenario = project_plant_scenario()
    plant_input = gate_dir / "docker-inputs/PLANT-013.json"
    plant_input.parent.mkdir(parents=True, exist_ok=True)
    plant_input.write_text(json.dumps(plant_scenario, indent=2) + "\n", encoding="utf-8")
    project = f"cpl-slice1-{os.getpid()}"
    compose_environment = environment | {
        "SIM_RUN_ID": run_id,
        "SIM_SCENARIO_PATH": str(SCENARIO.resolve()),
        "SIM_PLANT_SCENARIO_PATH": str(plant_input.resolve()),
        "SIM_ARTIFACTS_PATH": str(bundle.resolve()),
    }
    compose_log = bundle / "logs/compose.log"
    command = [
        "podman",
        "compose",
        "-p",
        project,
        "-f",
        str(COMPOSE),
        "up",
        "--build",
        "--abort-on-container-exit",
        "--exit-code-from",
        "coordinator",
    ]
    try:
        run_command(command, ROOT, compose_environment, compose_log, timeout=600)
    finally:
        subprocess.run(
            [
                "podman",
                "compose",
                "-p",
                project,
                "-f",
                str(COMPOSE),
                "down",
                "--volumes",
                "--remove-orphans",
            ],
            cwd=ROOT,
            env=compose_environment,
            stdout=subprocess.DEVNULL,
            stderr=subprocess.DEVNULL,
            check=False,
        )
    finalize_bundle(
        bundle,
        SCENARIO,
        run_id,
        "docker-centre-protocol",
        "wall",
        build_versions(environment, go),
    )
    validate_bundle(bundle)
    print(f"podman run={run_id}")
    return bundle


def project_plant_scenario() -> dict[str, Any]:
    scenario = json.loads(SCENARIO.read_text(encoding="utf-8"))
    actions: list[dict[str, Any]] = []
    for action in scenario["actions"]:
        if action["kind"] == "submit_movement":
            continue
        actions.append(action)
    return {
        "scenarioId": "PLANT-013",
        "schemaVersion": "1",
        "description": "Plant-side projection of integrated SIM-013; Center Runtime owns all field commands.",
        "seed": scenario["seed"],
        "profileId": scenario["profileId"],
        "clockMode": "wall",
        "maxSimulationTimeMs": scenario["maxSimulationTimeMs"],
        "actions": actions,
        "expectedInvariants": [
            "item_reaches_expected_exit",
            "rejected_write_has_no_effect",
            "connection_loss_recorded",
            "stale_quality_explicit",
            "restart_preserves_physical_state",
        ],
    }


def compare_domain_outcomes(virtual: Path, docker: Path) -> None:
    virtual_verdicts = json.loads((virtual / "invariants.json").read_text(encoding="utf-8"))["verdicts"]
    docker_verdicts = json.loads((docker / "invariants.json").read_text(encoding="utf-8"))["verdicts"]
    virtual_status = [(item["name"], item["status"]) for item in virtual_verdicts]
    docker_status = [(item["name"], item["status"]) for item in docker_verdicts]
    if virtual_status != docker_status:
        raise SliceFailure("virtual and Docker invariant decisions disagree")

    def confirmations(bundle: Path) -> list[tuple[str | None, str]]:
        result: list[tuple[str | None, str]] = []
        for line in (bundle / "timeline.ndjson").read_text(encoding="utf-8").splitlines():
            event = json.loads(line)
            if event["kind"] == "physical_confirmation_emitted":
                result.append((event.get("transitId"), event["correlationId"]))
        return result

    if confirmations(virtual) != confirmations(docker) or confirmations(virtual) != [
        ("transit-final", "sim-013-final")
    ]:
        raise SliceFailure("virtual and Docker physical confirmation decisions disagree")


def normalized_digest(timeline: Path) -> str:
    digest = hashlib.sha256()
    for line in timeline.read_text(encoding="utf-8").splitlines():
        event = json.loads(line)
        event["simulationRunId"] = "normalized"
        digest.update(json.dumps(event, sort_keys=True, separators=(",", ":")).encode())
        digest.update(b"\n")
    return digest.hexdigest()


def build_versions(environment: dict[str, str], go_executable: str) -> dict[str, str]:
    dotnet = subprocess.run(
        ["dotnet", "--version"],
        cwd=ROOT,
        env=environment,
        text=True,
        stdout=subprocess.PIPE,
        check=True,
    ).stdout.strip()
    go = subprocess.run(
        [go_executable, "env", "GOVERSION"],
        cwd=ROOT / "simulator",
        env=environment,
        text=True,
        stdout=subprocess.PIPE,
        check=True,
    ).stdout.strip()
    return {"dotnet": dotnet, "go": go, "centerRuntime": "line-control-v1", "simulator": "plant-v1"}


def resolve_go_toolchain(
    requested: str | None,
) -> tuple[str, tempfile.TemporaryDirectory[str] | None]:
    if requested:
        candidate = Path(requested)
        return (str(candidate.resolve()) if candidate.exists() else requested, None)

    if shutil.which("podman") is None:
        raise SliceFailure("Go is not on PATH and Podman is unavailable")

    temporary = tempfile.TemporaryDirectory(prefix="cpl-go-toolchain-")
    destination = Path(temporary.name)
    result = subprocess.run(
        [
            "podman",
            "run",
            "--rm",
            "-v",
            f"{destination}:/out:z",
            "docker.io/library/golang:1.26.5-alpine",
            "sh",
            "-c",
            "cp -a /usr/local/go/. /out/",
        ],
        cwd=ROOT,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        check=False,
    )
    if result.returncode != 0:
        temporary.cleanup()
        raise SliceFailure(f"Podman could not provide Go 1.26.5:\n{result.stdout}")
    go = destination / "bin/go"
    if not go.is_file():
        temporary.cleanup()
        raise SliceFailure("Podman Go image did not contain /usr/local/go/bin/go")
    return str(go), temporary


def run_command(
    command: list[str],
    directory: Path,
    environment: dict[str, str],
    log_path: Path,
    timeout: int = 120,
) -> None:
    result = run_command_unchecked(command, directory, environment, log_path, timeout)
    if result.returncode != 0:
        tail = "\n".join(log_path.read_text(encoding="utf-8").splitlines()[-40:])
        raise SliceFailure(f"command exited {result.returncode}: {' '.join(command)}\n{tail}")


def run_command_unchecked(
    command: list[str],
    directory: Path,
    environment: dict[str, str],
    log_path: Path,
    timeout: int,
) -> subprocess.CompletedProcess[str]:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    print("+", " ".join(command))
    with log_path.open("w", encoding="utf-8") as log:
        return subprocess.run(
            command,
            cwd=directory,
            env=environment,
            text=True,
            stdout=log,
            stderr=subprocess.STDOUT,
            timeout=timeout,
            check=False,
        )


def write_gate_summary(
    gate_dir: Path,
    gate_id: str,
    status: str,
    runs: list[Path],
    error: str | None = None,
) -> None:
    value: dict[str, Any] = {
        "gateId": gate_id,
        "status": status,
        "intendedBaseline": "Gate R S1-201 through S1-206 and Gate A S1-301 through S1-307",
        "latestRuns": [str(run.relative_to(ROOT)) for run in runs],
        "remainingUnknowns": [
            "production equipment mapping and timing",
            "hardware safety certification",
            "production throughput and scale",
            "customs, postal, and Network Core behavior",
        ],
    }
    if error is not None:
        value["error"] = error
    (gate_dir / "gate-summary.json").write_text(
        json.dumps(value, indent=2) + "\n",
        encoding="utf-8",
    )


def find_lab_root(start: Path) -> Path:
    for candidate in (start, *start.parents):
        if (candidate / "plugins/public-sanitizer").is_dir():
            return candidate
    raise SliceFailure("lab root with public sanitizer not found")


if __name__ == "__main__":
    raise SystemExit(main())
