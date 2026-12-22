#!/usr/bin/env python3
"""Build and execute the standalone Slice 1 simulator-ready gate."""

from __future__ import annotations

import argparse
import hashlib
import json
import os
import shutil
import signal
import socket
import subprocess
import sys
import time
from datetime import UTC, datetime
from pathlib import Path
from typing import Any


ROOT = Path(__file__).resolve().parents[1]
SIMULATOR = ROOT / "simulator"
PROFILE = ROOT / "contracts" / "simulation" / "synthetic-conveyor-v1.json"
SCENARIOS = tuple(sorted((ROOT / "scenarios" / "plant").glob("*.json")))
COMPOSE = ROOT / "deploy" / "simulator" / "compose.yaml"


class GateFailure(RuntimeError):
    pass


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Execute Gate C checks and the standalone S1-108 conformance gate."
    )
    parser.add_argument(
        "--go",
        default=os.environ.get("SIMULATOR_GO", shutil.which("go") or "go"),
        help="path to the pinned Go executable",
    )
    parser.add_argument(
        "--skip-docker",
        action="store_true",
        help="run deterministic local verification only; this cannot close S1-108",
    )
    args = parser.parse_args()

    if len(SCENARIOS) != 3:
        raise GateFailure(f"expected exactly three PLANT scenarios, found {len(SCENARIOS)}")
    gate_id = "simulator-gate-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    gate_dir = ROOT / "artifacts" / "simulator-gate" / gate_id
    gate_dir.mkdir(parents=True)
    print(f"gate={gate_id}")
    print(f"artifacts={gate_dir}")

    go = str(Path(args.go).resolve()) if Path(args.go).exists() else args.go
    environment = os.environ.copy()
    environment.update(
        {
            "GOCACHE": str(ROOT / "artifacts" / ".cache" / "go-build"),
            "CCACHE_DIR": str(ROOT / "artifacts" / ".cache" / "ccache"),
            "CC": "/usr/bin/gcc",
        }
    )

    local_runs: list[Path] = []
    docker_runs: list[Path] = []
    try:
        run_foundation_checks(go, environment, gate_dir)
        binaries = build_binaries(go, environment, gate_dir)
        prove_production_isolation(binaries["plantd"], gate_dir)

        for scenario in SCENARIOS:
            first = run_local(
                binaries, scenario, gate_dir, "a", environment
            )
            second = run_local(
                binaries, scenario, gate_dir, "b", environment
            )
            local_runs.extend((first, second))
            first_digest = normalized_digest(first / "timeline.ndjson")
            second_digest = normalized_digest(second / "timeline.ndjson")
            if first_digest != second_digest:
                raise GateFailure(
                    f"unstable replay for {scenario.stem}: {first_digest} != {second_digest}"
                )
            print(f"stable replay scenario={scenario.stem} digest={first_digest}")

        if not args.skip_docker:
            for index, scenario in enumerate(SCENARIOS, start=1):
                docker_runs.append(
                    run_docker(
                        binaries,
                        scenario,
                        gate_dir,
                        gate_id,
                        index,
                        environment,
                    )
                )

        status = "pass" if docker_runs else "partial"
        write_gate_summary(gate_dir, gate_id, status, local_runs, docker_runs)
        if status != "pass":
            print("local simulator verification passed; Docker lane was skipped, so S1-108 remains open")
            return 0
        print(f"S1-108 PASS gate={gate_id}")
        return 0
    except (GateFailure, OSError, subprocess.SubprocessError) as error:
        write_gate_summary(gate_dir, gate_id, "fail", local_runs, docker_runs, str(error))
        print(f"S1-108 FAIL: {error}", file=sys.stderr)
        return 1


def run_foundation_checks(
    go: str, environment: dict[str, str], gate_dir: Path
) -> None:
    version_log = gate_dir / "logs" / "go-version.log"
    run_command([go, "env", "GOVERSION"], SIMULATOR, environment, version_log)
    if version_log.read_text(encoding="utf-8").strip() != "go1.26.12":
        raise GateFailure("simulator gate requires the pinned Go 1.26.12 toolchain")

    commands = [
        ([sys.executable, "scripts/validate_docs.py"], ROOT),
        ([sys.executable, "scripts/check_public_safety.py"], ROOT),
        (["dotnet", "build", "CustomsPostalLogistics.sln", "-m:1"], ROOT),
        (
            [
                "dotnet",
                "run",
                "--project",
                "tests/ArchitectureChecks/ArchitectureChecks.csproj",
                "--no-build",
            ],
            ROOT,
        ),
        ([go, "test", "./..."], SIMULATOR),
        ([go, "test", "-race", "./..."], SIMULATOR),
        ([go, "vet", "./..."], SIMULATOR),
    ]
    for index, (command, directory) in enumerate(commands, start=1):
        run_command(
            command,
            directory,
            environment,
            gate_dir / "logs" / f"foundation-{index:02d}.log",
        )

    lab_root = find_lab_root(ROOT)
    sanitizer = lab_root / "plugins" / "public-sanitizer" / "scripts" / "scan_public_sanitizer.py"
    run_command(
        [sys.executable, str(sanitizer), "--repo", "workspace/product/customs-postal-logistics"],
        lab_root,
        environment,
        gate_dir / "logs" / "lab-public-sanitizer.log",
    )


def build_binaries(
    go: str, environment: dict[str, str], gate_dir: Path
) -> dict[str, Path]:
    binary_dir = gate_dir / "bin"
    binary_dir.mkdir(parents=True)
    result: dict[str, Path] = {}
    for name, package in (
        ("plantd", "./cmd/plantd"),
        ("plant-probe", "./cmd/plant-probe"),
        ("evidence-check", "./cmd/evidence-check"),
    ):
        binary = binary_dir / name
        build_environment = environment | {"CGO_ENABLED": "0"}
        run_command(
            [go, "build", "-trimpath", "-o", str(binary), package],
            SIMULATOR,
            build_environment,
            gate_dir / "logs" / f"build-{name}.log",
        )
        result[name] = binary
    return result


def prove_production_isolation(plantd: Path, gate_dir: Path) -> None:
    result = subprocess.run(
        [str(plantd), "--environment", "production"],
        cwd=ROOT,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        check=False,
    )
    (gate_dir / "logs" / "production-isolation.log").write_text(
        result.stdout, encoding="utf-8"
    )
    if result.returncode == 0 or "non-production only" not in result.stdout:
        raise GateFailure("production-mode startup did not reject the simulator")


def run_local(
    binaries: dict[str, Path],
    scenario: Path,
    gate_dir: Path,
    repeat: str,
    environment: dict[str, str],
) -> Path:
    scenario_id = json.loads(scenario.read_text(encoding="utf-8"))["scenarioId"]
    run_id = f"{gate_dir.name}-{scenario_id.lower()}-virtual-{repeat}"
    bundle = ROOT / "artifacts" / "simulation" / run_id
    (bundle / "logs").mkdir(parents=True)
    modbus_port = free_port()
    control_port = free_port()
    command = [
        str(binaries["plantd"]),
        "--profile",
        str(PROFILE),
        "--scenario",
        str(scenario),
        "--run-id",
        run_id,
        "--artifacts",
        str(bundle),
        "--modbus-address",
        f"127.0.0.1:{modbus_port}",
        "--control-address",
        f"127.0.0.1:{control_port}",
        "--environment",
        "simulation",
        "--lane",
        "deterministic-virtual",
    ]
    with (bundle / "logs" / "plantd-process.log").open("w", encoding="utf-8") as log:
        process = subprocess.Popen(
            command,
            cwd=ROOT,
            env=environment,
            text=True,
            stdout=log,
            stderr=subprocess.STDOUT,
        )
        try:
            run_command(
                [
                    str(binaries["plant-probe"]),
                    "--profile",
                    str(PROFILE),
                    "--scenario",
                    str(scenario),
                    "--modbus-address",
                    f"127.0.0.1:{modbus_port}",
                    "--control-url",
                    f"http://127.0.0.1:{control_port}",
                    "--log-file",
                    str(bundle / "logs" / "probe.log"),
                ],
                ROOT,
                environment,
                bundle / "logs" / "probe-process.log",
            )
        finally:
            stop_process(process)
    if process.returncode != 0:
        raise GateFailure(f"plantd exited {process.returncode} for {run_id}")
    validate_bundle(
        binaries["evidence-check"],
        bundle,
        environment,
        gate_dir / "logs" / f"evidence-{run_id}.log",
    )
    return bundle


def run_docker(
    binaries: dict[str, Path],
    scenario: Path,
    gate_dir: Path,
    gate_id: str,
    index: int,
    environment: dict[str, str],
) -> Path:
    data = json.loads(scenario.read_text(encoding="utf-8"))
    data["clockMode"] = "wall"
    scenario_id = data["scenarioId"]
    resolved = gate_dir / "docker-inputs" / f"{scenario_id}.json"
    resolved.parent.mkdir(parents=True, exist_ok=True)
    resolved.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8")

    run_id = f"{gate_id}-{scenario_id.lower()}-docker"
    bundle = ROOT / "artifacts" / "simulation" / run_id
    bundle.mkdir(parents=True)
    bundle.chmod(0o777)
    project = f"cpl-sim-{os.getpid()}-{index}"
    compose_environment = environment | {
        "SIM_RUN_ID": run_id,
        "SIM_SCENARIO_PATH": str(resolved.resolve()),
        "SIM_ARTIFACTS_PATH": str(bundle.resolve()),
    }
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
        "probe",
    ]
    try:
        run_command(
            command,
            ROOT,
            compose_environment,
            gate_dir / "logs" / f"docker-{scenario_id}.log",
            timeout=300,
        )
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
    validate_bundle(
        binaries["evidence-check"],
        bundle,
        environment,
        gate_dir / "logs" / f"evidence-{run_id}.log",
    )
    return bundle


def validate_bundle(
    evidence_check: Path,
    bundle: Path,
    environment: dict[str, str],
    log_path: Path,
) -> None:
    run_command(
        [str(evidence_check), str(bundle)],
        ROOT,
        environment,
        log_path,
    )


def run_command(
    command: list[str],
    directory: Path,
    environment: dict[str, str],
    log_path: Path,
    timeout: int = 120,
) -> None:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    print("+", " ".join(command))
    with log_path.open("w", encoding="utf-8") as log:
        result = subprocess.run(
            command,
            cwd=directory,
            env=environment,
            text=True,
            stdout=log,
            stderr=subprocess.STDOUT,
            timeout=timeout,
            check=False,
        )
    if result.returncode != 0:
        tail = "\n".join(log_path.read_text(encoding="utf-8").splitlines()[-30:])
        raise GateFailure(
            f"command exited {result.returncode}: {' '.join(command)}\n{tail}"
        )


def stop_process(process: subprocess.Popen[str]) -> None:
    if process.poll() is not None:
        return
    process.send_signal(signal.SIGTERM)
    try:
        process.wait(timeout=10)
    except subprocess.TimeoutExpired:
        process.kill()
        process.wait(timeout=5)


def free_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as listener:
        listener.bind(("127.0.0.1", 0))
        return int(listener.getsockname()[1])


def normalized_digest(timeline: Path) -> str:
    digest = hashlib.sha256()
    with timeline.open(encoding="utf-8") as stream:
        for line in stream:
            event = json.loads(line)
            event["simulationRunId"] = "normalized"
            event["sourceTime"] = ""
            event["receivedTime"] = ""
            digest.update(
                json.dumps(event, sort_keys=True, separators=(",", ":")).encode()
            )
            digest.update(b"\n")
    return digest.hexdigest()


def write_gate_summary(
    gate_dir: Path,
    gate_id: str,
    status: str,
    local_runs: list[Path],
    docker_runs: list[Path],
    error: str | None = None,
) -> None:
    summary: dict[str, Any] = {
        "gateId": gate_id,
        "status": status,
        "intendedBaseline": "Gate C plus standalone Conveyor Plant Simulator S1-101 through S1-108",
        "latestRuns": [str(path.relative_to(ROOT)) for path in local_runs + docker_runs],
        "remainingUnknowns": [
            "Center Runtime behavior",
            "production register maps and equipment timing",
            "hardware safety certification",
            "production throughput and scale",
        ],
    }
    if error:
        summary["error"] = error
    (gate_dir / "gate-summary.json").write_text(
        json.dumps(summary, indent=2) + "\n", encoding="utf-8"
    )
    markdown = f"""# Simulator Gate Summary

## Intended baseline

Gate C plus standalone Conveyor Plant Simulator S1-101 through S1-108.

## Latest result

- Gate: `{gate_id}`
- Status: `{status}`
- Deterministic runs: `{len(local_runs)}`
- Docker protocol runs: `{len(docker_runs)}`

## Remaining unknowns

Center Runtime behavior, production equipment compatibility, hardware safety,
and production scale remain unclaimed.
"""
    if error:
        markdown += f"\n## Failure\n\n{error}\n"
    (gate_dir / "summary.md").write_text(markdown, encoding="utf-8")


def find_lab_root(start: Path) -> Path:
    for candidate in (start, *start.parents):
        if (candidate / "plugins" / "public-sanitizer").is_dir():
            return candidate
    raise GateFailure("lab root with public-sanitizer plugin was not found")


if __name__ == "__main__":
    sys.exit(main())
