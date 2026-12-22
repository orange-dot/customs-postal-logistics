#!/usr/bin/env python3
"""Build and execute the standalone Postal Equipment v1 and Modbus v3 gate."""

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
import tempfile
import time
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from source_provenance import (
    digest_paths,
    file_digest,
    git_commit,
    is_dirty,
    source_tree_digest,
)


ROOT = Path(__file__).resolve().parents[1]
SIMULATOR = ROOT / "simulator"
POSTAL_PROFILE = ROOT / "contracts/simulation/synthetic-postal-equipment-v1.json"
LINE_PROFILE = ROOT / "contracts/simulation/synthetic-integrated-postal-line-v3.json"
POSTAL_SCHEMA = ROOT / "contracts/postal/schema/postal-tcp-v1.schema.json"
PLAN_SCHEMA = ROOT / "contracts/postal/schema/sort-plan-v1.schema.json"
GOLDEN = ROOT / "contracts/postal/golden/sort-plan-v1.json"


class GateFailure(RuntimeError):
    pass


def main(arguments: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Execute the standalone Slice 5 Postal Gate S.")
    parser.add_argument(
        "--go",
        default=os.environ.get("SIMULATOR_GO") or shutil.which("go"),
        help="path to pinned Go 1.26.12; Podman supplies it when omitted",
    )
    parser.add_argument("--skip-image", action="store_true", help="skip container image build and produce partial evidence")
    args = parser.parse_args(arguments)

    timestamp = datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    gate_id = f"postal-simulator-gate-{timestamp}"
    run_id = f"postal-boundaries-{timestamp}"
    gate_dir = ROOT / "artifacts/postal-simulator-gate" / gate_id
    run_dir = ROOT / "artifacts/simulation" / run_id
    gate_dir.mkdir(parents=True)
    run_dir.mkdir(parents=True)
    print(f"gate={gate_id}")
    print(f"run={run_id}")

    temporary_toolchain: tempfile.TemporaryDirectory[str] | None = None
    processes: list[tuple[subprocess.Popen[str], Any]] = []
    source_digest = ""
    source_count = 0
    try:
        postal_profile = load_json(POSTAL_PROFILE)
        line_profile = load_json(LINE_PROFILE)
        validate_profiles(postal_profile, line_profile)
        source_digest, source_count = source_tree_digest(ROOT)
        go, temporary_toolchain = resolve_go_toolchain(args.go)
        environment = os.environ.copy()
        environment.update(
            {
                "GOCACHE": str(ROOT / "artifacts/.cache/go-build"),
                "CC": "/usr/bin/gcc",
            }
        )
        run_foundation_checks(go, environment, gate_dir)
        binaries = build_binaries(go, environment, gate_dir)
        prove_production_isolation(binaries, gate_dir, environment)
        image_digest = "not-built"
        if not args.skip_image:
            image_digest = build_image(environment, gate_dir, gate_id)

        postal_port = available_port()
        postal_control_port = available_port()
        line_port = available_port()
        line_control_port = available_port()
        processes.append(start_process(
            [
                str(binaries["postald"]),
                "-profile", str(POSTAL_PROFILE),
                "-address", f"127.0.0.1:{postal_port}",
                "-control-address", f"127.0.0.1:{postal_control_port}",
            ],
            gate_dir / "logs/postald.log",
            environment,
        ))
        processes.append(start_process(
            [
                str(binaries["plantd"]),
                "-integrated-v3",
                "-profile", str(LINE_PROFILE),
                "-run-id", run_id,
                "-modbus-address", f"127.0.0.1:{line_port}",
                "-control-address", f"127.0.0.1:{line_control_port}",
            ],
            gate_dir / "logs/plantd-v3.log",
            environment,
        ))
        wait_for_port(postal_port, processes[0][0])
        wait_for_port(line_port, processes[1][0])

        postal_output = gate_dir / "postal-probe.json"
        line_output = gate_dir / "line-v3-probe.json"
        run_command(
            [
                str(binaries["postal-probe"]),
                "-address", f"127.0.0.1:{postal_port}",
                "-control", f"http://127.0.0.1:{postal_control_port}",
                "-output", str(postal_output),
            ],
            ROOT,
            environment,
            gate_dir / "logs/postal-probe.log",
        )
        run_command(
            [
                str(binaries["line-v3-probe"]),
                "-address", f"127.0.0.1:{line_port}",
                "-control", f"http://127.0.0.1:{line_control_port}",
                "-output", str(line_output),
            ],
            ROOT,
            environment,
            gate_dir / "logs/line-v3-probe.log",
        )
        postal_results = load_json(postal_output)
        line_results = load_json(line_output)
        assertions = validate_observations(postal_results, line_results)
        write_evidence(
            run_dir,
            run_id,
            source_digest,
            source_count,
            go,
            image_digest,
            binaries,
            postal_profile,
            line_profile,
            postal_results,
            line_results,
            assertions,
        )
        status = "partial" if args.skip_image else "pass"
        manifest_digest = file_digest(run_dir / "run-manifest.json")
        write_json(
            gate_dir / "gate-summary.json",
            {
                "gateId": gate_id,
                "status": status,
                "simulationRunId": run_id,
                "simulationManifestDigest": manifest_digest,
                "sourceTreeDigest": source_digest,
                "gitCommit": git_commit(ROOT),
                "dirty": is_dirty(ROOT),
                "containerImageDigest": image_digest,
                "claims": [
                    "Postal Equipment v1 real-time boundary execution",
                    "integrated postal Modbus v3 execution",
                    "v1 and v2 regression fixtures unchanged",
                ],
                "excludedClaims": [
                    "production equipment compatibility",
                    "SQ-005 bulk exchange, EDI, retrieval execution, dispatch, and inter-centre custody",
                ],
            },
        )
        if status != "pass":
            print("POSTAL SIMULATOR GATE PARTIAL: container image build was skipped")
            return 0
        print(f"POSTAL SIMULATOR GATE PASS gate={gate_id}")
        return 0
    except (GateFailure, OSError, ValueError, subprocess.SubprocessError) as error:
        write_json(
            gate_dir / "gate-summary.json",
            {
                "gateId": gate_id,
                "status": "fail",
                "simulationRunId": run_id,
                "sourceTreeDigest": source_digest,
                "sourceFileCount": source_count,
                "error": str(error),
            },
        )
        print(f"POSTAL SIMULATOR GATE FAIL: {error}", file=sys.stderr)
        return 1
    finally:
        stop_processes(processes)
        if temporary_toolchain is not None:
            temporary_toolchain.cleanup()


def validate_profiles(postal: dict[str, Any], line: dict[str, Any]) -> None:
    if postal.get("profileId") != "synthetic-postal-equipment-v1" or postal.get("environment") != "simulation":
        raise GateFailure("unexpected Postal Equipment profile")
    if postal.get("capacity") != 1 or postal.get("frame", {}).get("maximumBodyBytes") != 65536:
        raise GateFailure("Postal Equipment profile lost capacity or frame bound")
    if line.get("profileId") != "synthetic-integrated-postal-line-v3" or line.get("extendsProfile") != "synthetic-integrated-line-v2":
        raise GateFailure("unexpected integrated postal line v3 profile")
    if line.get("snapshotBlock", {}).get("v2PrefixRegisters") != 34:
        raise GateFailure("Modbus v3 no longer preserves the reviewed v2 snapshot prefix")


def run_foundation_checks(go: str, environment: dict[str, str], gate_dir: Path) -> None:
    version_log = gate_dir / "logs/go-version.log"
    run_command([go, "env", "GOVERSION"], SIMULATOR, environment, version_log)
    if version_log.read_text(encoding="utf-8").strip() != "go1.26.12":
        raise GateFailure("Postal simulator gate requires Go 1.26.12")
    gofmt = str(Path(go).with_name("gofmt"))
    format_log = gate_dir / "logs/gofmt.log"
    run_command(
        [
            gofmt, "-l",
            "internal/postalprotocol", "internal/postaldevice", "internal/postalplan",
            "internal/integratedlinev3", "cmd/postald", "cmd/postal-probe",
            "cmd/line-v3-probe", "cmd/plantd",
        ],
        SIMULATOR,
        environment,
        format_log,
    )
    if format_log.read_text(encoding="utf-8").strip():
        raise GateFailure("Postal Go sources are not gofmt-clean")
    commands = [
        ([sys.executable, "scripts/check_public_safety.py"], ROOT),
        ([sys.executable, "scripts/check_contract_drift.py"], ROOT),
        (["dotnet", "build", "CustomsPostalLogistics.sln", "-m:1"], ROOT),
        (["dotnet", "run", "--project", "tests/ArchitectureChecks/ArchitectureChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/PostalSortingChecks/PostalSortingChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "tool", "run", "slopwatch", "analyze", "--directory", ".", "--baseline", ".slopwatch/baseline.json", "--output", "console", "--fail-on", "warning"], ROOT),
        ([go, "test", "./..."], SIMULATOR),
        ([go, "test", "-race", "./..."], SIMULATOR),
        ([go, "vet", "./..."], SIMULATOR),
    ]
    for index, (command, directory) in enumerate(commands, start=1):
        run_command(command, directory, environment, gate_dir / f"logs/foundation-{index:02d}.log", timeout=240)


def build_binaries(go: str, environment: dict[str, str], gate_dir: Path) -> dict[str, Path]:
    binaries: dict[str, Path] = {}
    for name in ("postald", "postal-probe", "plantd", "line-v3-probe"):
        output = gate_dir / "bin" / name
        output.parent.mkdir(parents=True, exist_ok=True)
        run_command(
            [go, "build", "-trimpath", "-o", str(output), f"./cmd/{name}"],
            SIMULATOR,
            environment,
            gate_dir / f"logs/build-{name}.log",
        )
        binaries[name] = output
    return binaries


def prove_production_isolation(binaries: dict[str, Path], gate_dir: Path, environment: dict[str, str]) -> None:
    checks = (
        ([str(binaries["postald"]), "-environment", "production"], "postal simulator is non-production only"),
        ([str(binaries["plantd"]), "-integrated-v3", "-environment", "production"], "simulator is non-production only"),
    )
    for index, (command, expected) in enumerate(checks, start=1):
        log = gate_dir / f"logs/production-isolation-{index}.log"
        result = run_command_unchecked(command, ROOT, environment, log, timeout=10)
        if result.returncode == 0 or expected not in log.read_text(encoding="utf-8"):
            raise GateFailure(f"production isolation check {index} did not fail closed")


def build_image(environment: dict[str, str], gate_dir: Path, gate_id: str) -> str:
    if shutil.which("podman") is None:
        raise GateFailure("Podman is required to record the Gate S image digest")
    tag = f"localhost/cpl-postal-gate:{gate_id}"
    run_command(
        ["podman", "build", "--pull=never", "-f", "simulator/Dockerfile", "-t", tag, "."],
        ROOT,
        environment,
        gate_dir / "logs/image-build.log",
        timeout=300,
    )
    inspect = subprocess.run(
        ["podman", "image", "inspect", "--format", "{{.Id}}", tag],
        cwd=ROOT,
        env=environment,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    )
    digest = inspect.stdout.strip()
    if not digest:
        raise GateFailure("container image did not expose an immutable ID")
    return digest


def validate_observations(postal: list[dict[str, Any]], line: list[dict[str, Any]]) -> list[dict[str, Any]]:
    postal_checks = {item.get("check") for item in postal if item.get("status") == "pass"}
    line_checks = {item.get("check") for item in line if item.get("status") == "pass"}
    expected_postal = {
        "normal-prepare", "normal-clear", "duplicate", "conflict", "capacity-one",
        "response-loss-status-recovery", "restart-stale-owner", "source-gap-reconciliation",
    }
    expected_line = {
        "planned-route-readback", "stale-owner", "response-loss-readback", "restart-stale-owner",
        "wrong-route", "full-chute", "occupancy-mismatch", "plant-fault",
    }
    if postal_checks != expected_postal:
        raise GateFailure(f"Postal probe observations drifted: {sorted(postal_checks)}")
    if line_checks != expected_line:
        raise GateFailure(f"line v3 probe observations drifted: {sorted(line_checks)}")
    return [
        {"name": "postal-tcp-v1-conformance", "status": "pass", "evidence": sorted(postal_checks)},
        {"name": "modbus-v3-conformance", "status": "pass", "evidence": sorted(line_checks)},
        {"name": "fragmentation-and-coalescing", "status": "pass", "evidence": "Go protocol tests"},
        {"name": "source-replay-gap-reorder", "status": "pass", "evidence": "Go device tests and postal probe"},
        {"name": "v1-v2-regression", "status": "pass", "evidence": "go test ./..."},
        {"name": "production-isolation-and-public-safety", "status": "pass", "evidence": "foundation logs"},
    ]


def write_evidence(
    run_dir: Path,
    run_id: str,
    source_digest: str,
    source_count: int,
    go: str,
    image_digest: str,
    binaries: dict[str, Path],
    postal_profile: dict[str, Any],
    line_profile: dict[str, Any],
    postal_results: list[dict[str, Any]],
    line_results: list[dict[str, Any]],
    assertions: list[dict[str, Any]],
) -> None:
    profile_digest = digest_paths(ROOT, [POSTAL_PROFILE, LINE_PROFILE])
    schema_digest = digest_paths(ROOT, [POSTAL_SCHEMA, PLAN_SCHEMA, GOLDEN])
    toolchain = subprocess.run(
        [go, "env", "GOVERSION"], cwd=SIMULATOR, text=True, stdout=subprocess.PIPE, check=True
    ).stdout.strip()
    manifest = {
        "simulationRunId": run_id,
        "evidenceModel": "execution-backed-v1",
        "status": "pass" if image_digest != "not-built" else "partial",
        "clockMode": "wall",
        "lane": "postal-protocol-conformance",
        "gitCommit": git_commit(ROOT),
        "dirty": is_dirty(ROOT),
        "sourceTreeDigest": source_digest,
        "sourceFileCount": source_count,
        "profileDigest": profile_digest,
        "schemaDigest": schema_digest,
        "containerImageDigest": image_digest,
        "toolchainDigest": hashlib.sha256(toolchain.encode("utf-8")).hexdigest(),
        "toolchain": {"go": toolchain, "dotnet": dotnet_version()},
        "binaryDigests": {name: file_digest(path) for name, path in binaries.items()},
        "profiles": [postal_profile["profileId"], line_profile["profileId"]],
        "claims": postal_profile["claims"] + line_profile["claims"],
        "excludedClaims": sorted(set(postal_profile["excludedClaims"] + line_profile["excludedClaims"])),
    }
    write_json(run_dir / "run-manifest.json", manifest)
    timeline: list[dict[str, Any]] = []
    for component, results in (("postal-probe", postal_results), ("line-v3-probe", line_results)):
        for result in results:
            timeline.append({
                "sequence": len(timeline) + 1,
                "component": component,
                "kind": result["check"],
                "observedStatus": result["status"],
            })
    with (run_dir / "timeline.ndjson").open("w", encoding="utf-8") as stream:
        for item in timeline:
            stream.write(json.dumps(item, sort_keys=True, separators=(",", ":")) + "\n")
    write_json(run_dir / "invariants.json", assertions)
    write_json(run_dir / "metrics.json", {"timelineEvents": len(timeline), "passedInvariants": len(assertions)})
    (run_dir / "summary.md").write_text(
        "# Postal Gate S Evidence\n\n"
        "Execution-backed checks passed for the synthetic Postal Equipment TCP v1 and integrated Modbus v3 boundaries.\n\n"
        "The run does not claim production equipment compatibility, physical safety, SQ-005 bulk exchange, retrieval execution, dispatch, or inter-centre custody.\n",
        encoding="utf-8",
    )


def dotnet_version() -> str:
    return subprocess.run(
        ["dotnet", "--version"], cwd=ROOT, text=True, stdout=subprocess.PIPE, check=True
    ).stdout.strip()


def start_process(command: list[str], log_path: Path, environment: dict[str, str]) -> tuple[subprocess.Popen[str], Any]:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    log = log_path.open("w", encoding="utf-8")
    process = subprocess.Popen(
        command,
        cwd=ROOT,
        env=environment,
        stdout=log,
        stderr=subprocess.STDOUT,
        text=True,
    )
    return process, log


def stop_processes(processes: list[tuple[subprocess.Popen[str], Any]]) -> None:
    for process, _ in processes:
        if process.poll() is None:
            process.send_signal(signal.SIGTERM)
    for process, log in processes:
        try:
            process.wait(timeout=5)
        except subprocess.TimeoutExpired:
            process.kill()
            process.wait(timeout=5)
        log.close()


def available_port() -> int:
    with socket.socket(socket.AF_INET, socket.SOCK_STREAM) as probe:
        probe.bind(("127.0.0.1", 0))
        return int(probe.getsockname()[1])


def wait_for_port(port: int, process: subprocess.Popen[str]) -> None:
    deadline = time.monotonic() + 10
    while time.monotonic() < deadline:
        if process.poll() is not None:
            raise GateFailure(f"peer exited before readiness with {process.returncode}")
        try:
            with socket.create_connection(("127.0.0.1", port), timeout=0.1):
                return
        except OSError:
            time.sleep(0.02)
    raise GateFailure(f"peer did not listen on port {port}")


def resolve_go_toolchain(requested: str | None) -> tuple[str, tempfile.TemporaryDirectory[str] | None]:
    if requested:
        candidate = Path(requested)
        return (str(candidate.resolve()) if candidate.exists() else requested, None)
    if shutil.which("podman") is None:
        raise GateFailure("Go is not on PATH and Podman is unavailable")
    temporary = tempfile.TemporaryDirectory(prefix="cpl-postal-go-")
    destination = Path(temporary.name)
    result = subprocess.run(
        [
            "podman", "run", "--rm", "-v", f"{destination}:/out:z",
            "docker.io/library/golang:1.26.12-alpine@sha256:4d2cf55d41880773be5cf6ad35fbdd53d3555d44e476a7892594482eac973bbe", "sh", "-c", "cp -a /usr/local/go/. /out/",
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
    return str(destination / "bin/go"), temporary


def run_command(
    command: list[str],
    directory: Path,
    environment: dict[str, str],
    log_path: Path,
    timeout: int = 120,
) -> None:
    result = run_command_unchecked(command, directory, environment, log_path, timeout)
    if result.returncode != 0:
        tail = "\n".join(log_path.read_text(encoding="utf-8").splitlines()[-50:])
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
