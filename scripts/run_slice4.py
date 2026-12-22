#!/usr/bin/env python3
"""Run the canonical Slice 4 integrated import-line acceptance gate."""

from __future__ import annotations

import argparse
import json
import os
import re
import secrets
import shutil
import subprocess
import sys
import tempfile
import time
from datetime import UTC, datetime
from pathlib import Path

from compose_logs import collect_compose_logs
from slice4_evidence import Slice4EvidenceError, validate_bundle, write_bundle
from source_provenance import (
    digest_paths,
    file_digest,
    git_commit,
    is_dirty,
    source_tree_digest,
    value_digest,
)


ROOT = Path(__file__).resolve().parents[1]
SIMULATOR = ROOT / "simulator"
COMPOSE = ROOT / "deploy/slice4/compose.yaml"
SCENARIOS = tuple(sorted((ROOT / "scenarios/slice4").glob("*.json")))
POSTGRES_IMAGE = "postgres:18.4-alpine3.24@sha256:9a8afca54e7861fd90fab5fdf4c42477a6b1cb7d293595148e674e0a3181de15"


class Slice4Failure(RuntimeError):
    pass


def main(argv: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Execute the canonical Slice 4 acceptance gate.")
    parser.add_argument("--skip-compose", action="store_true")
    parser.add_argument("--skip-prerequisite", action="store_true")
    parser.add_argument("--prerequisite-run-id")
    parser.add_argument("--go", default=os.environ.get("SIMULATOR_GO") or shutil.which("go"))
    args = parser.parse_args(argv)
    if args.skip_prerequisite and not args.prerequisite_run_id:
        parser.error("--skip-prerequisite requires --prerequisite-run-id")
    if not SCENARIOS:
        parser.error("Slice 4 scenarios are missing")

    gate_id = "slice4-gate-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    gate_dir = ROOT / "artifacts/slice4-gate" / gate_id
    gate_dir.mkdir(parents=True)
    (gate_dir / "logs").mkdir()
    print(f"gate={gate_id}")
    environment = os.environ.copy()
    environment.update(
        {
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_SKIP_FIRST_TIME_EXPERIENCE": "1",
            "GOCACHE": str(ROOT / "artifacts/.cache/go-build"),
            "CCACHE_DIR": str(ROOT / "artifacts/.cache/ccache"),
            "CC": "/usr/bin/gcc",
        }
    )
    prerequisite_run_id = args.prerequisite_run_id
    prerequisite_manifest_digest: str | None = None
    runs: list[Path] = []
    build: dict[str, object] = {}
    temporary_toolchain: tempfile.TemporaryDirectory[str] | None = None
    try:
        go, temporary_toolchain = resolve_go(args.go)
        environment["SIMULATOR_GO"] = go
        run_foundation(go, environment, gate_dir)
        if not args.skip_prerequisite:
            prerequisite_run_id, prerequisite_manifest_digest = run_prerequisite(
                go, environment, gate_dir
            )
        assert prerequisite_run_id is not None
        if prerequisite_manifest_digest is None:
            prerequisite_manifest_digest = prerequisite_digest(prerequisite_run_id)
        build = build_provenance(go, environment)
        for scenario in SCENARIOS:
            scenario_data = read_json(scenario)
            run_id = f"{gate_id}-{scenario_data['scenarioId'].lower()}-{scenario_data['variantId']}-virtual"
            bundle = ROOT / "artifacts/simulation" / run_id
            observations = gate_dir / "observations" / f"{run_id}.json"
            run_virtual_execution(scenario, observations, environment, gate_dir, run_id)
            write_bundle(
                bundle,
                scenario,
                observations,
                run_id,
                "test-only-transactional-port",
                prerequisite_run_id,
                prerequisite_manifest_digest,
                build,
            )
            runs.append(bundle)
            print(f"virtual run={run_id}")

        compose_bundle: Path | None = None
        if not args.skip_compose:
            compose_bundle = run_compose(
                gate_id,
                prerequisite_run_id,
                prerequisite_manifest_digest,
                go,
                environment,
                gate_dir,
                build,
            )
            runs.append(compose_bundle)
            compare_projection(find_normal_virtual(runs), compose_bundle)

        ensure_terminal_coverage(runs)
        write_gate_manifest(
            gate_dir,
            gate_id,
            "pass" if compose_bundle else "partial",
            prerequisite_run_id,
            prerequisite_manifest_digest,
            runs,
            build,
        )
        if compose_bundle is None:
            print(f"SLICE 4 PARTIAL gate={gate_id}: Compose lane skipped")
        else:
            print(f"SLICE 4 PASS gate={gate_id}")
        return 0
    except (Slice4Failure, Slice4EvidenceError, OSError, ValueError, subprocess.SubprocessError) as error:
        write_gate_manifest(
            gate_dir,
            gate_id,
            "fail",
            prerequisite_run_id,
            prerequisite_manifest_digest,
            runs,
            build,
            str(error),
        )
        print(f"SLICE 4 FAIL: {error}", file=sys.stderr)
        return 1
    finally:
        if temporary_toolchain is not None:
            temporary_toolchain.cleanup()


def run_foundation(go: str, environment: dict[str, str], gate_dir: Path) -> None:
    commands = (
        (["dotnet", "tool", "restore"], ROOT),
        (["dotnet", "tool", "run", "slopwatch", "analyze", "-d", ".", "--fail-on", "warning"], ROOT),
        ([sys.executable, "scripts/validate_docs.py"], ROOT),
        ([sys.executable, "scripts/check_public_safety.py"], ROOT),
        ([sys.executable, "scripts/check_contract_drift.py"], ROOT),
        (["dotnet", "restore", "CustomsPostalLogistics.sln", "--locked-mode"], ROOT),
        (["dotnet", "build", "CustomsPostalLogistics.sln", "-m:1", "--no-restore"], ROOT),
        (["dotnet", "run", "--project", "tests/ArchitectureChecks/ArchitectureChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/LineHandlingChecks/LineHandlingChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/XrayChecks/XrayChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/Slice4Checks/Slice4Checks.csproj", "--no-build"], ROOT),
        ([go, "test", "./..."], SIMULATOR),
        ([go, "test", "-race", "./..."], SIMULATOR),
        ([go, "vet", "./..."], SIMULATOR),
    )
    for index, (command, directory) in enumerate(commands, start=1):
        run(command, directory, environment, gate_dir / f"logs/foundation-{index:02d}.log", timeout=300)

    production = environment | {
        "CPL_ENVIRONMENT": "production",
        "CPL_CENTER_PROFILE": "synthetic-integrated-line-v2",
        "CPL_CUSTOMS_READER_CREDENTIAL": "simulation-only",
        "CENTER_RUNTIME_POSTGRES": "Host=unreachable",
    }
    log = gate_dir / "logs/production-isolation.log"
    result = run_unchecked(
        ["dotnet", "run", "--project", "src/CenterRuntime.Host/CenterRuntime.Host.csproj", "--no-build"],
        ROOT,
        production,
        log,
        timeout=30,
    )
    if result.returncode == 0 or "simulation-only" not in log.read_text(encoding="utf-8"):
        raise Slice4Failure("integrated runtime production isolation did not fail closed")

    no_db = environment | {
        "CPL_ENVIRONMENT": "simulation",
        "CPL_CENTER_PROFILE": "synthetic-integrated-line-v2",
        "CPL_XRAY_PROTOCOL_VERSION": "2",
        "CPL_CUSTOMS_READER_CREDENTIAL": "simulation-only",
    }
    no_db.pop("CENTER_RUNTIME_POSTGRES", None)
    log = gate_dir / "logs/no-database-fallback.log"
    result = run_unchecked(
        ["dotnet", "run", "--project", "src/CenterRuntime.Host/CenterRuntime.Host.csproj", "--no-build"],
        ROOT,
        no_db,
        log,
        timeout=30,
    )
    if result.returncode == 0 or "no runtime fallback exists" not in log.read_text(encoding="utf-8"):
        raise Slice4Failure("database absence selected a runtime fallback")


def run_prerequisite(
    go: str, environment: dict[str, str], gate_dir: Path
) -> tuple[str, str]:
    log = gate_dir / "logs/slice2-prerequisite.log"
    run(
        [sys.executable, "scripts/run_xray_simulator_gate.py", "--go", go],
        ROOT,
        environment,
        log,
        timeout=600,
    )
    match = re.search(r"^run=(\S+)$", log.read_text(encoding="utf-8"), re.MULTILINE)
    if match is None:
        raise Slice4Failure("Slice 2 prerequisite did not report its simulation run ID")
    run_id = match.group(1)
    return run_id, prerequisite_digest(run_id)


def prerequisite_digest(run_id: str) -> str:
    manifest = ROOT / "artifacts/simulation" / run_id / "run-manifest.json"
    if not manifest.is_file():
        raise Slice4Failure(f"Slice 2 prerequisite manifest is missing: {manifest}")
    return file_digest(manifest)


def run_virtual_execution(
    scenario: Path,
    observations: Path,
    environment: dict[str, str],
    gate_dir: Path,
    run_id: str,
) -> None:
    run(
        [
            "dotnet",
            "run",
            "--project",
            "tests/Slice4Evidence/Slice4Evidence.csproj",
            "--no-build",
            "--",
            "--scenario",
            str(scenario),
            "--output",
            str(observations),
        ],
        ROOT,
        environment,
        gate_dir / "logs" / f"{run_id}-executor.log",
        timeout=120,
    )


def run_compose(
    gate_id: str,
    prerequisite_run_id: str,
    prerequisite_manifest_digest: str,
    go: str,
    environment: dict[str, str],
    gate_dir: Path,
    build: dict[str, object],
) -> Path:
    run_id = f"{gate_id}-sim-016-normal-release-compose"
    project = f"cpl-slice4-{os.getpid()}"
    simulator_image = f"localhost/{project}-simulator:{gate_id}"
    center_image = f"localhost/{project}-center:{gate_id}"
    compose_environment = environment | {
        "SIM_RUN_ID": run_id,
        "SIM_CONTROL_TOKEN": secrets.token_urlsafe(32),
        "SIMULATOR_IMAGE": simulator_image,
        "CENTER_IMAGE": center_image,
        "SLICE4_OBSERVATIONS_DIR": str((gate_dir / "observations").resolve()),
    }
    observations_directory = gate_dir / "observations"
    observations_directory.mkdir(parents=True, exist_ok=True)
    observations_directory.chmod(0o777)
    base = ["podman", "compose", "-p", project, "-f", str(COMPOSE)]
    compose_log = gate_dir / "logs/compose.log"
    try:
        run(
            ["podman", "build", "--tag", simulator_image, "--file", "simulator/Dockerfile", "."],
            ROOT,
            compose_environment,
            gate_dir / "logs/simulator-image-build.log",
            timeout=900,
        )
        run(
            ["podman", "build", "--tag", center_image, "--file", "CenterRuntime.Dockerfile", "."],
            ROOT,
            compose_environment,
            gate_dir / "logs/center-image-build.log",
            timeout=900,
        )
        run(
            [
                *base,
                "up",
                "-d",
                "--no-deps",
                "postgres",
                "plant",
                "xray",
                "matrix",
                "registration",
                "customs",
            ],
            ROOT,
            compose_environment,
            compose_log,
            timeout=900,
        )
        wait_for_postgres(
            base,
            compose_environment,
            gate_dir / "logs/postgres-ready.log",
            "postgres",
            "center_runtime",
        )
        run(
            [*base, "run", "--rm", "--no-deps", "migrator"],
            ROOT,
            compose_environment,
            gate_dir / "logs/migrator.log",
            timeout=180,
        )
        run(
            [*base, "up", "-d", "--no-deps", "center-runtime"],
            ROOT,
            compose_environment,
            gate_dir / "logs/center-start.log",
            timeout=180,
        )
        wait_for_center(base, compose_environment, gate_dir / "logs/center-live.log")
        run(
            [*base, "run", "--rm", "--no-deps", "scenario-coordinator"],
            ROOT,
            compose_environment,
            gate_dir / "logs/scenario-coordinator.log",
            timeout=120,
        )
        run(
            [*base, "run", "--rm", "--no-deps", "slice4-projection-reader"],
            ROOT,
            compose_environment,
            gate_dir / "logs/slice4-projection-reader.log",
            timeout=120,
        )
        run([*base, "stop", "center-runtime"], ROOT, compose_environment, gate_dir / "logs/center-stop.log")
        for service in ("line-probe", "xray-probe", "registration-probe", "customs-probe", "postgres-check"):
            run(
                [*base, "run", "--rm", service],
                ROOT,
                compose_environment,
                gate_dir / f"logs/{service}.log",
                timeout=180,
            )
        scenario = ROOT / "scenarios/slice4/SIM-016-normal-release.json"
        bundle = ROOT / "artifacts/simulation" / run_id
        observations = gate_dir / "observations" / f"{run_id}.json"
        if not observations.is_file():
            raise Slice4Failure("Compose projection reader did not produce executed observations")
        write_bundle(
            bundle,
            scenario,
            observations,
            run_id,
            "compose-postgresql-and-protocol-peers",
            prerequisite_run_id,
            prerequisite_manifest_digest,
            build | {"postgresImage": POSTGRES_IMAGE},
        )
        for source in gate_dir.glob("logs/*.log"):
            if source.name in {
                "line-probe.log",
                "xray-probe.log",
                "registration-probe.log",
                "customs-probe.log",
                "postgres-check.log",
                "postgres-ready.log",
                "migrator.log",
                "center-start.log",
                "center-live.log",
                "scenario-coordinator.log",
                "slice4-projection-reader.log",
            }:
                shutil.copy2(source, bundle / "logs" / source.name)
        validate_bundle(bundle)
        print(f"compose run={run_id}")
        return bundle
    finally:
        collect_compose_logs(project, gate_dir / "logs/containers")
        run_unchecked(
            [*base, "down", "--volumes", "--remove-orphans"],
            ROOT,
            compose_environment,
            gate_dir / "logs/compose-down.log",
            timeout=180,
        )


def ensure_terminal_coverage(runs: list[Path]) -> None:
    confirmations: set[str] = set()
    for bundle in runs:
        manifest = read_json(bundle / "run-manifest.json")
        confirmations.update(manifest["projectedOutcome"]["physicalConfirmations"])
    expected = {"ReleasedHandoffConfirmed", "CustomsInspectionConfirmed", "CustomsHoldConfirmed"}
    if confirmations != expected:
        raise Slice4Failure(f"import terminal coverage mismatch: {sorted(confirmations)}")


def find_normal_virtual(runs: list[Path]) -> Path:
    return next(
        bundle for bundle in runs
        if read_json(bundle / "run-manifest.json")["variantId"] == "normal-release"
        and read_json(bundle / "run-manifest.json")["evidenceLane"] == "test-only-transactional-port"
    )


def wait_for_postgres(
    base: list[str],
    environment: dict[str, str],
    log: Path,
    service: str,
    database: str,
) -> None:
    wait_for_service_command(
        [*base, "exec", "-T", service, "pg_isready", "-U", "center_runtime", "-d", database],
        environment,
        log,
        f"PostgreSQL service {service}",
    )


def wait_for_center(base: list[str], environment: dict[str, str], log: Path) -> None:
    wait_for_service_command(
        [
            *base,
            "exec",
            "-T",
            "center-runtime",
            "/app/center/CenterRuntime.Host",
            "healthcheck",
            "--url",
            "http://127.0.0.1:18081/health/live",
        ],
        environment,
        log,
        "Center Runtime",
    )


def wait_for_service_command(
    command: list[str],
    environment: dict[str, str],
    log: Path,
    subject: str,
) -> None:
    deadline = time.monotonic() + 60
    log.parent.mkdir(parents=True, exist_ok=True)
    with log.open("w", encoding="utf-8") as stream:
        while time.monotonic() < deadline:
            result = subprocess.run(
                command,
                cwd=ROOT,
                env=environment,
                text=True,
                stdout=stream,
                stderr=subprocess.STDOUT,
                check=False,
            )
            if result.returncode == 0:
                return
            time.sleep(0.1)
    raise Slice4Failure(f"{subject} did not become ready for the Slice 4 Compose lane")


def compare_projection(left: Path, right: Path) -> None:
    left_projection = read_json(left / "run-manifest.json")["projectedOutcome"]
    right_projection = read_json(right / "run-manifest.json")["projectedOutcome"]
    if left_projection != right_projection:
        raise Slice4Failure("virtual/Compose projected outcomes differ")


def build_provenance(go: str, environment: dict[str, str]) -> dict[str, object]:
    dotnet_sdk = subprocess.run(
            ["dotnet", "--version"], cwd=ROOT, env=environment,
            text=True, stdout=subprocess.PIPE, check=True,
        ).stdout.strip()
    go_version = subprocess.run(
            [go, "env", "GOVERSION"], cwd=SIMULATOR, env=environment,
            text=True, stdout=subprocess.PIPE, check=True,
        ).stdout.strip()
    tree_digest, source_file_count = source_tree_digest(ROOT)
    profiles = sorted((ROOT / "contracts/simulation").glob("synthetic-*-v*.json"))
    schemas = sorted((ROOT / "contracts/simulation/schema").glob("*.json"))
    container_inputs = [ROOT / "CenterRuntime.Dockerfile", ROOT / "simulator/Dockerfile", COMPOSE]
    return {
        "gitCommit": git_commit(ROOT),
        "dirty": is_dirty(ROOT),
        "sourceTreeDigest": tree_digest,
        "sourceFileCount": source_file_count,
        "dotnetSdk": dotnet_sdk,
        "go": go_version,
        "profilesDigest": digest_paths(ROOT, profiles),
        "schemasDigest": digest_paths(ROOT, schemas),
        "toolchainDigest": value_digest(
            dotnet_sdk, go_version, file_digest(ROOT / "global.json")
        ),
        "containerInputsDigest": value_digest(
            digest_paths(ROOT, container_inputs), POSTGRES_IMAGE
        ),
        "postgresImage": POSTGRES_IMAGE,
    }


def write_gate_manifest(
    gate_dir: Path,
    gate_id: str,
    status: str,
    prerequisite_run_id: str | None,
    prerequisite_manifest_digest: str | None,
    runs: list[Path],
    build: dict[str, object],
    error: str | None = None,
) -> None:
    value = {
        "gateId": gate_id,
        "status": status,
        "slice2Prerequisite": {
            "scenarioIds": ["SIM-014", "SIM-015"],
            "simulationRunId": prerequisite_run_id,
            "manifestDigest": prerequisite_manifest_digest,
        },
        "slice4RunIds": [path.name for path in runs],
        "buildAndProfileProvenance": build,
        "gitCommit": build.get("gitCommit"),
        "dirty": build.get("dirty"),
        "sourceTreeDigest": build.get("sourceTreeDigest"),
        "postgresImage": POSTGRES_IMAGE,
        "claimsLimitedTo": "integrated import flow",
        "excludedClaims": [
            "Postal Sorting", "EDI", "Independent Control", "production compatibility",
            "X-ray mechanics or imaging", "hardware safety",
        ],
    }
    if error:
        value["error"] = error
    (gate_dir / "gate-manifest.json").write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")
    (gate_dir / "summary.md").write_text(
        f"# Slice 4 gate {gate_id}\n\nStatus: `{status}`. The three DP2 terminals apply only to the import flow. "
        "No Postal Sorting, EDI, Independent Control, production compatibility, X-ray mechanics/imaging, "
        "or hardware-safety claim is made.\n",
        encoding="utf-8",
    )


def resolve_go(value: str | None) -> tuple[str, tempfile.TemporaryDirectory[str] | None]:
    if value and Path(value).is_file():
        return str(Path(value).resolve()), None
    if shutil.which("podman") is None:
        raise Slice4Failure("Go is not on PATH and Podman is unavailable")
    temporary = tempfile.TemporaryDirectory(prefix="cpl-slice4-go-")
    destination = Path(temporary.name)
    result = subprocess.run(
        [
            "podman", "run", "--rm", "-v", f"{destination}:/out:z",
            "docker.io/library/golang:1.26.12-alpine@sha256:4d2cf55d41880773be5cf6ad35fbdd53d3555d44e476a7892594482eac973bbe", "sh", "-c",
            "cp -a /usr/local/go/. /out/",
        ],
        cwd=ROOT,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.STDOUT,
        check=False,
    )
    go = destination / "bin/go"
    if result.returncode != 0 or not go.is_file():
        temporary.cleanup()
        raise Slice4Failure(f"Podman could not provide Go 1.26.12: {result.stdout}")
    return str(go), temporary


def run(command: list[str], cwd: Path, environment: dict[str, str], log: Path, timeout: int = 120) -> None:
    result = run_unchecked(command, cwd, environment, log, timeout)
    if result.returncode != 0:
        raise Slice4Failure(f"command failed ({result.returncode}): {' '.join(command)}; see {log}")


def run_unchecked(
    command: list[str], cwd: Path, environment: dict[str, str], log: Path, timeout: int,
) -> subprocess.CompletedProcess[str]:
    log.parent.mkdir(parents=True, exist_ok=True)
    with log.open("w", encoding="utf-8") as stream:
        return subprocess.run(
            command, cwd=cwd, env=environment, text=True,
            stdout=stream, stderr=subprocess.STDOUT, timeout=timeout, check=False,
        )


def read_json(path: Path) -> dict[str, object]:
    return json.loads(path.read_text(encoding="utf-8"))


if __name__ == "__main__":
    raise SystemExit(main())
