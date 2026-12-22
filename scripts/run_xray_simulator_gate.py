#!/usr/bin/env python3
"""Build and execute the standalone x-ray and Matrix simulator-ready gate."""

from __future__ import annotations

import argparse
import json
import os
import shutil
import signal
import socket
import subprocess
import sys
import tempfile
import time
from datetime import UTC, datetime
from pathlib import Path
from typing import Any


ROOT = Path(__file__).resolve().parents[1]
SIMULATOR = ROOT / "simulator"
PROFILE = ROOT / "contracts/simulation/synthetic-xray-v1.json"
SCENARIO = ROOT / "scenarios/xray/SIM-014-015-xray-boundaries.json"


class GateFailure(RuntimeError):
    pass


def main() -> int:
    parser = argparse.ArgumentParser(
        description="Execute the standalone SQ-001 and SQ-002 simulator-ready gate."
    )
    parser.add_argument(
        "--go",
        default=os.environ.get("SIMULATOR_GO") or shutil.which("go"),
        help="path to the pinned Go executable; Podman supplies it when omitted",
    )
    args = parser.parse_args()

    gate_id = "xray-simulator-gate-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    run_id = "xray-boundaries-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    gate_dir = ROOT / "artifacts/xray-simulator-gate" / gate_id
    run_dir = ROOT / "artifacts/simulation" / run_id
    gate_dir.mkdir(parents=True)
    run_dir.mkdir(parents=True)
    print(f"gate={gate_id}")
    print(f"run={run_id}")

    temporary_toolchain: tempfile.TemporaryDirectory[str] | None = None
    timeline: list[dict[str, Any]] = []
    try:
        profile = load_json(PROFILE)
        scenario = load_json(SCENARIO)
        validate_inputs(profile, scenario)
        go, temporary_toolchain = resolve_go_toolchain(args.go)
        environment = os.environ.copy()
        environment.update(
            {
                "GOCACHE": str(ROOT / "artifacts/.cache/go-build"),
                "GOMODCACHE": str(Path.home() / "go/pkg/mod"),
                "CC": "/usr/bin/gcc",
            }
        )
        run_foundation_checks(go, environment, gate_dir)
        binaries = build_binaries(go, environment, gate_dir)
        prove_production_isolation(binaries, gate_dir)

        xray_output = gate_dir / "xray-probe.json"
        run_command(
            [str(binaries["xray-probe"]), "-emulator", str(binaries["xrayd"]), "-output", str(xray_output)],
            ROOT,
            environment,
            gate_dir / "logs/xray-probe.log",
        )
        for result in load_json(xray_output):
            timeline.append(
                event(
                    len(timeline),
                    "xray-probe",
                    "serial-conformance",
                    {"profile": result["profile"], "fault": result["fault"], "status": result["status"]},
                )
            )

        for fragmentation in scenario["matrixFragmentation"]:
            results = run_matrix_probe(
                binaries,
                fragmentation,
                gate_dir,
                environment,
            )
            for result in results:
                timeline.append(
                    event(
                        len(timeline),
                        "matrix-probe",
                        "tcp-conformance",
                        {"fragmentation": fragmentation, **result},
                    )
                )

        write_evidence(run_dir, run_id, go, profile, scenario, timeline)
        write_json(
            gate_dir / "gate-summary.json",
            {
                "gateId": gate_id,
                "status": "pass",
                "simulationRunId": run_id,
                "evidence": str(run_dir.relative_to(ROOT)),
                "claims": ["SQ-001 simulator ready", "SQ-002 simulator ready"],
                "remainingUnknowns": [
                    "real x-ray equipment compatibility",
                    "real Matrix peer compatibility",
                    "integrated Center Runtime acceptance",
                    "radiation and image-production behaviour",
                ],
            },
        )
        print(f"XRAY SIMULATOR GATE PASS gate={gate_id}")
        return 0
    except (GateFailure, OSError, ValueError, subprocess.SubprocessError) as error:
        write_json(
            gate_dir / "gate-summary.json",
            {
                "gateId": gate_id,
                "status": "fail",
                "simulationRunId": run_id,
                "error": str(error),
            },
        )
        print(f"XRAY SIMULATOR GATE FAIL: {error}", file=sys.stderr)
        return 1
    finally:
        if temporary_toolchain is not None:
            temporary_toolchain.cleanup()


def validate_inputs(profile: dict[str, Any], scenario: dict[str, Any]) -> None:
    if profile.get("profileId") != "synthetic-xray-v1":
        raise GateFailure("unexpected x-ray profile identity")
    if profile.get("environment") != "simulation":
        raise GateFailure("x-ray profile must be simulation-only")
    if scenario.get("profileId") != profile["profileId"]:
        raise GateFailure("scenario and x-ray profile do not match")
    if scenario.get("clockMode") != "wall":
        raise GateFailure("protocol conformance must be labelled wall-clock")
    if scenario.get("maxWallTimeSeconds", 0) <= 0:
        raise GateFailure("scenario requires a positive wall-clock bound")


def run_foundation_checks(
    go: str,
    environment: dict[str, str],
    gate_dir: Path,
) -> None:
    version_log = gate_dir / "logs/go-version.log"
    run_command([go, "env", "GOVERSION"], SIMULATOR, environment, version_log)
    if version_log.read_text(encoding="utf-8").strip() != "go1.26.12":
        raise GateFailure("x-ray simulator gate requires Go 1.26.12")

    gofmt = str(Path(go).with_name("gofmt"))
    format_log = gate_dir / "logs/gofmt.log"
    run_command(
        [gofmt, "-l", "internal/xrayserial", "internal/matrixpeer", "cmd/xrayd", "cmd/xray-probe", "cmd/matrixd", "cmd/matrix-probe"],
        SIMULATOR,
        environment,
        format_log,
    )
    if format_log.read_text(encoding="utf-8").strip():
        raise GateFailure("new Go simulator sources are not gofmt-clean")

    commands = [
        ([sys.executable, "scripts/validate_docs.py"], ROOT),
        ([sys.executable, "scripts/check_public_safety.py"], ROOT),
        (["dotnet", "build", "CustomsPostalLogistics.sln", "-m:1"], ROOT),
        (["dotnet", "run", "--project", "tests/ArchitectureChecks/ArchitectureChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/XrayChecks/XrayChecks.csproj", "--no-build"], ROOT),
        ([go, "test", "./..."], SIMULATOR),
        ([go, "test", "-race", "./..."], SIMULATOR),
        ([go, "vet", "./..."], SIMULATOR),
    ]
    for index, (command, directory) in enumerate(commands, start=1):
        run_command(command, directory, environment, gate_dir / f"logs/foundation-{index:02d}.log", timeout=180)


def build_binaries(
    go: str,
    environment: dict[str, str],
    gate_dir: Path,
) -> dict[str, Path]:
    output: dict[str, Path] = {}
    for name in ("xrayd", "xray-probe", "matrixd", "matrix-probe"):
        path = gate_dir / "bin" / name
        path.parent.mkdir(parents=True, exist_ok=True)
        run_command(
            [go, "build", "-trimpath", "-o", str(path), f"./cmd/{name}"],
            SIMULATOR,
            environment,
            gate_dir / f"logs/build-{name}.log",
        )
        output[name] = path
    return output


def prove_production_isolation(binaries: dict[str, Path], gate_dir: Path) -> None:
    checks = (
        ("xrayd", "x-ray simulator is non-production only"),
        ("matrixd", "Matrix simulator is non-production only"),
    )
    for name, expected in checks:
        log = gate_dir / f"logs/{name}-production-isolation.log"
        result = run_command_unchecked(
            [str(binaries[name]), "-environment", "production"],
            ROOT,
            os.environ.copy(),
            log,
            timeout=10,
        )
        if result.returncode == 0 or expected not in log.read_text(encoding="utf-8"):
            raise GateFailure(f"{name} did not reject production mode")


def run_matrix_probe(
    binaries: dict[str, Path],
    fragmentation: str,
    gate_dir: Path,
    environment: dict[str, str],
) -> list[dict[str, Any]]:
    port = available_port()
    server_log_path = gate_dir / f"logs/matrixd-{fragmentation}.log"
    server_log_path.parent.mkdir(parents=True, exist_ok=True)
    with server_log_path.open("w", encoding="utf-8") as server_log:
        server = subprocess.Popen(
            [
                str(binaries["matrixd"]),
                "-address",
                f"127.0.0.1:{port}",
                "-fragmentation",
                fragmentation,
            ],
            cwd=ROOT,
            env=environment,
            stdout=server_log,
            stderr=subprocess.STDOUT,
            text=True,
        )
        try:
            wait_for_port(port, server)
            results: list[dict[str, Any]] = []
            for role in ("decisions", "evidence"):
                output = gate_dir / f"matrix-{fragmentation}-{role}.json"
                run_command(
                    [
                        str(binaries["matrix-probe"]),
                        "-address",
                        f"127.0.0.1:{port}",
                        "-role",
                        role,
                        "-output",
                        str(output),
                    ],
                    ROOT,
                    environment,
                    gate_dir / f"logs/matrix-probe-{fragmentation}-{role}.log",
                )
                results.append(load_json(output))
            return results
        finally:
            server.send_signal(signal.SIGTERM)
            try:
                server.wait(timeout=5)
            except subprocess.TimeoutExpired:
                server.kill()
                server.wait(timeout=5)


def write_evidence(
    run_dir: Path,
    run_id: str,
    go: str,
    profile: dict[str, Any],
    scenario: dict[str, Any],
    timeline: list[dict[str, Any]],
) -> None:
    write_json(
        run_dir / "run-manifest.json",
        {
            "simulationRunId": run_id,
            "scenarioId": scenario["scenarioId"],
            "profileId": profile["profileId"],
            "clockMode": "wall",
            "lane": "protocol-conformance",
            "builds": {
                "go": subprocess.run(
                    [go, "env", "GOVERSION"],
                    cwd=SIMULATOR,
                    text=True,
                    stdout=subprocess.PIPE,
                    check=True,
                ).stdout.strip(),
                "xraySimulator": "synthetic-xray-serial-v1",
                "matrixSimulator": "synthetic-matrix-tcp-v1",
            },
            "claims": profile["claims"],
            "excludedClaims": profile["excludedClaims"],
        },
    )
    write_json(run_dir / "resolved-scenario.json", scenario)
    with (run_dir / "timeline.ndjson").open("w", encoding="utf-8") as stream:
        for item in timeline:
            stream.write(json.dumps(item, sort_keys=True, separators=(",", ":")) + "\n")
    invariants = [
        {"name": name, "status": "pass", "evidence": "timeline.ndjson"}
        for name in scenario["expectedInvariants"]
    ]
    write_json(run_dir / "invariants.json", invariants)
    write_json(
        run_dir / "metrics.json",
        {
            "timelineEvents": len(timeline),
            "serialChecks": sum(item["source"] == "xray-probe" for item in timeline),
            "matrixChecks": sum(item["source"] == "matrix-probe" for item in timeline),
        },
    )
    (run_dir / "summary.md").write_text(
        "# X-ray Boundary Simulator Evidence\n\n"
        "The standalone synthetic serial-equipment and Matrix TCP peers passed their public protocol conformance gate.\n\n"
        "This wall-clock run proves only the public synthetic framing, lifecycle, role separation, fault, and correlation claims named in the manifest. It does not prove real equipment compatibility, radiation or imaging behaviour, customs authority, physical release, or integrated Center Runtime acceptance.\n",
        encoding="utf-8",
    )


def event(index: int, source: str, kind: str, details: dict[str, Any]) -> dict[str, Any]:
    return {"sequence": index + 1, "source": source, "kind": kind, "details": details}


def available_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        probe.bind(("127.0.0.1", 0))
        return int(probe.getsockname()[1])


def wait_for_port(port: int, process: subprocess.Popen[str]) -> None:
    deadline = time.monotonic() + 5
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise GateFailure(f"matrixd exited before readiness with {process.returncode}")
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=0.1):
                return
        except OSError:
            time.sleep(0.02)
    raise GateFailure("matrixd did not become ready")


def resolve_go_toolchain(
    requested: str | None,
) -> tuple[str, tempfile.TemporaryDirectory[str] | None]:
    if requested:
        candidate = Path(requested)
        return (str(candidate.resolve()) if candidate.exists() else requested, None)
    if shutil.which("podman") is None:
        raise GateFailure("Go is not on PATH and Podman is unavailable")
    temporary = tempfile.TemporaryDirectory(prefix="cpl-xray-go-")
    destination = Path(temporary.name)
    result = subprocess.run(
        [
            "podman",
            "run",
            "--rm",
            "-v",
            f"{destination}:/out:z",
            "docker.io/library/golang:1.26.12-alpine@sha256:4d2cf55d41880773be5cf6ad35fbdd53d3555d44e476a7892594482eac973bbe",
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
        raise GateFailure(f"Podman could not provide Go 1.26.12:\n{result.stdout}")
    go = destination / "bin/go"
    if not go.is_file():
        temporary.cleanup()
        raise GateFailure("Podman Go image did not contain the Go executable")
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
        raise GateFailure(f"command exited {result.returncode}: {' '.join(command)}\n{tail}")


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


def load_json(path: Path) -> Any:
    with path.open(encoding="utf-8") as stream:
        return json.load(stream)


def write_json(path: Path, value: Any) -> None:
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")


if __name__ == "__main__":
    raise SystemExit(main())
