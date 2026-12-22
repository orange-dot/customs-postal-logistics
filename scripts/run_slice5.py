#!/usr/bin/env python3
"""Run Slice 5 from repaired Slice 4 proof to physically confirmed sorting."""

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
from slice4_evidence import validate_bundle as validate_slice4_bundle
from slice5_evidence import Slice5EvidenceError, validate_bundle, write_bundle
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
COMPOSE = ROOT / "deploy/slice5/compose.yaml"
CATALOG = ROOT / "scenarios/slice5/slice5-acceptance-v1.json"
POSTGRES_IMAGE = "postgres:18.4-alpine3.24@sha256:9a8afca54e7861fd90fab5fdf4c42477a6b1cb7d293595148e674e0a3181de15"
NARROW_PROJECTION_FIELDS = (
    "postalSortCaseId",
    "routeIntentId",
    "caseRevision",
    "recognitionOutcome",
    "exceptionReason",
    "routeProgress",
    "physicalOutcome",
    "recognitionHistoryHead",
    "pinnedPlanKey",
    "pinnedPlanChecksum",
    "pinnedPlanStatus",
    "logicalDestination",
    "expectedPort",
    "observedPort",
    "controllerPrepareStatus",
    "controllerClearStatus",
    "controllerSlotReady",
    "retrievalRequired",
)


class Slice5Failure(RuntimeError):
    pass


def main(arguments: list[str] | None = None) -> int:
    parser = argparse.ArgumentParser(description="Execute the canonical Slice 5 acceptance gate.")
    parser.add_argument("--skip-compose", action="store_true", help="run prerequisite and virtual lanes but leave Gate A partial")
    parser.add_argument("--go", default=os.environ.get("SIMULATOR_GO") or shutil.which("go"))
    args = parser.parse_args(arguments)

    gate_id = "slice5-gate-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    gate_dir = ROOT / "artifacts/slice5-gate" / gate_id
    gate_dir.mkdir(parents=True)
    (gate_dir / "logs").mkdir()
    (gate_dir / "observations").mkdir()
    print(f"gate={gate_id}")
    print(f"artifacts={gate_dir}")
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
    initial_digest, initial_count = source_tree_digest(ROOT)
    temporary_toolchain: tempfile.TemporaryDirectory[str] | None = None
    slice4: dict[str, object] = {}
    postal_gate: dict[str, object] = {}
    build: dict[str, object] = {
        "gitCommit": git_commit(ROOT),
        "dirty": is_dirty(ROOT),
        "sourceTreeDigest": initial_digest,
        "sourceFileCount": initial_count,
    }
    runs: list[Path] = []
    try:
        go, temporary_toolchain = resolve_go(args.go)
        environment["SIMULATOR_GO"] = go

        slice4 = run_slice4_prerequisite(go, environment, gate_dir, initial_digest)
        postal_gate = run_postal_gate_prerequisite(go, environment, gate_dir, initial_digest)
        run_foundation(go, environment, gate_dir)

        image_namespace = gate_id.lower()
        simulator_tag = f"localhost/cpl-{image_namespace}-simulator"
        center_tag = f"localhost/cpl-{image_namespace}-center"
        image_ids = build_images(simulator_tag, center_tag, environment, gate_dir)
        build = build_provenance(go, environment, image_ids)
        require_source_digest(initial_digest, build["sourceTreeDigest"], "foundation or image build")

        virtual_bundle = run_virtual(
            gate_id,
            environment,
            gate_dir,
            slice4,
            postal_gate,
            build,
        )
        runs.append(virtual_bundle)

        compose_bundle: Path | None = None
        if not args.skip_compose:
            compose_bundle = run_compose(
                gate_id,
                simulator_tag,
                center_tag,
                environment,
                gate_dir,
                slice4,
                postal_gate,
                build,
            )
            runs.append(compose_bundle)
            compare_narrow_projection(virtual_bundle, compose_bundle)

        final_digest, final_count = source_tree_digest(ROOT)
        require_source_digest(initial_digest, final_digest, "Slice 5 execution")
        if final_count != initial_count:
            raise Slice5Failure("source file count changed during Slice 5 execution")
        status = "pass" if compose_bundle is not None else "partial"
        write_gate_manifest(gate_dir, gate_id, status, slice4, postal_gate, runs, build)
        if status == "pass":
            print(f"SLICE 5 PASS gate={gate_id}")
        else:
            print(f"SLICE 5 PARTIAL gate={gate_id}: Compose lane skipped")
        return 0
    except (Slice5Failure, Slice5EvidenceError, OSError, ValueError, subprocess.SubprocessError) as error:
        write_gate_manifest(gate_dir, gate_id, "fail", slice4, postal_gate, runs, build, str(error))
        print(f"SLICE 5 FAIL: {error}", file=sys.stderr)
        return 1
    finally:
        if temporary_toolchain is not None:
            temporary_toolchain.cleanup()


def run_slice4_prerequisite(
    go: str,
    environment: dict[str, str],
    gate_dir: Path,
    expected_source_digest: str,
) -> dict[str, object]:
    log = gate_dir / "logs/slice4-prerequisite.log"
    run(
        [sys.executable, "scripts/run_slice4.py", "--go", go],
        ROOT,
        environment,
        log,
        timeout=3600,
    )
    gate_id = reported_value(log, "gate")
    manifest_path = ROOT / "artifacts/slice4-gate" / gate_id / "gate-manifest.json"
    manifest = read_json(manifest_path)
    if manifest.get("status") != "pass":
        raise Slice5Failure("Slice 4 prerequisite is partial or failed")
    require_source_digest(expected_source_digest, manifest.get("sourceTreeDigest"), "Slice 4 prerequisite")
    run_ids = manifest.get("slice4RunIds")
    if not isinstance(run_ids, list) or not run_ids:
        raise Slice5Failure("Slice 4 prerequisite has no execution-backed runs")
    for run_id in run_ids:
        bundle = ROOT / "artifacts/simulation" / str(run_id)
        validate_slice4_bundle(bundle)
        if read_json(bundle / "run-manifest.json").get("evidenceModel") != "execution-backed-v2":
            raise Slice5Failure("Slice 4 prerequisite includes declarative or legacy evidence")
    print(f"slice4-prerequisite={gate_id}")
    return {
        "gateId": gate_id,
        "status": "pass",
        "manifestDigest": file_digest(manifest_path),
        "sourceTreeDigest": expected_source_digest,
        "runIds": run_ids,
    }


def run_postal_gate_prerequisite(
    go: str,
    environment: dict[str, str],
    gate_dir: Path,
    expected_source_digest: str,
) -> dict[str, object]:
    log = gate_dir / "logs/postal-gate-s-prerequisite.log"
    run(
        [sys.executable, "scripts/run_postal_simulator_gate.py", "--go", go],
        ROOT,
        environment,
        log,
        timeout=1800,
    )
    gate_id = reported_value(log, "gate")
    run_id = reported_value(log, "run")
    gate_manifest_path = ROOT / "artifacts/postal-simulator-gate" / gate_id / "gate-summary.json"
    run_manifest_path = ROOT / "artifacts/simulation" / run_id / "run-manifest.json"
    gate_manifest = read_json(gate_manifest_path)
    run_manifest = read_json(run_manifest_path)
    if gate_manifest.get("status") != "pass" or run_manifest.get("status") != "pass":
        raise Slice5Failure("Postal Gate S prerequisite is partial or failed")
    if run_manifest.get("evidenceModel") != "execution-backed-v1":
        raise Slice5Failure("Postal Gate S prerequisite is declarative or legacy evidence")
    require_source_digest(expected_source_digest, gate_manifest.get("sourceTreeDigest"), "Postal Gate S")
    require_source_digest(expected_source_digest, run_manifest.get("sourceTreeDigest"), "Postal Gate S run")
    simulation_digest = file_digest(run_manifest_path)
    if gate_manifest.get("simulationManifestDigest") != simulation_digest:
        raise Slice5Failure("Postal Gate S simulation manifest digest is inconsistent")
    print(f"postal-gate-s-prerequisite={gate_id}")
    return {
        "gateId": gate_id,
        "simulationRunId": run_id,
        "status": "pass",
        "manifestDigest": file_digest(gate_manifest_path),
        "simulationManifestDigest": simulation_digest,
        "sourceTreeDigest": expected_source_digest,
    }


def run_foundation(go: str, environment: dict[str, str], gate_dir: Path) -> None:
    commands: list[tuple[list[str], Path]] = [
        (["dotnet", "tool", "restore"], ROOT),
        (["dotnet", "tool", "run", "slopwatch", "analyze", "--directory", ".", "--baseline", ".slopwatch/baseline.json", "--fail-on", "warning"], ROOT),
        ([sys.executable, "scripts/validate_docs.py"], ROOT),
        ([sys.executable, "scripts/check_repository_safety.py"], ROOT),
        ([sys.executable, "scripts/check_public_safety.py"], ROOT),
        ([sys.executable, "scripts/check_contract_drift.py"], ROOT),
        (["dotnet", "restore", "CustomsPostalLogistics.sln", "--locked-mode"], ROOT),
        (["dotnet", "build", "CustomsPostalLogistics.sln", "-m:1", "--no-restore"], ROOT),
        (["dotnet", "tool", "run", "dotnet-ef", "migrations", "has-pending-model-changes", "--project", "src/CenterRuntime.Postgres/CenterRuntime.Postgres.csproj", "--startup-project", "src/CenterRuntime.DatabaseMigrator/CenterRuntime.DatabaseMigrator.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/ArchitectureChecks/ArchitectureChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/LineHandlingChecks/LineHandlingChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/XrayChecks/XrayChecks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/Slice4Checks/Slice4Checks.csproj", "--no-build"], ROOT),
        (["dotnet", "run", "--project", "tests/PostalSortingChecks/PostalSortingChecks.csproj", "--no-build"], ROOT),
        ([go, "test", "./..."], SIMULATOR),
        ([go, "test", "-race", "./..."], SIMULATOR),
        ([go, "vet", "./..."], SIMULATOR),
    ]
    gofmt = str(Path(go).with_name("gofmt"))
    go_sources = sorted(str(path.relative_to(SIMULATOR)) for path in SIMULATOR.rglob("*.go"))
    commands.insert(13, ([gofmt, "-l", *go_sources], SIMULATOR))
    for index, (command, directory) in enumerate(commands, start=1):
        log = gate_dir / f"logs/foundation-{index:02d}.log"
        run(command, directory, environment, log, timeout=600)
        if command[0] == gofmt and log.read_text(encoding="utf-8").strip():
            raise Slice5Failure("Go sources are not gofmt-clean")

    production = environment | {
        "CPL_ENVIRONMENT": "production",
        "CPL_CENTER_PROFILE": "synthetic-integrated-postal-line-v3",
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
        raise Slice5Failure("production profile accepted a synthetic peer, plan, or control API")

    no_database = environment | {
        "CPL_ENVIRONMENT": "simulation",
        "CPL_CENTER_PROFILE": "synthetic-integrated-postal-line-v3",
        "CPL_XRAY_PROTOCOL_VERSION": "2",
        "CPL_CUSTOMS_READER_CREDENTIAL": "simulation-only",
    }
    no_database.pop("CENTER_RUNTIME_POSTGRES", None)
    log = gate_dir / "logs/no-database-fallback.log"
    result = run_unchecked(
        ["dotnet", "run", "--project", "src/CenterRuntime.Host/CenterRuntime.Host.csproj", "--no-build"],
        ROOT,
        no_database,
        log,
        timeout=30,
    )
    if result.returncode == 0 or "no runtime fallback exists" not in log.read_text(encoding="utf-8"):
        raise Slice5Failure("database absence selected a runtime sort-plan or state fallback")


def build_images(
    simulator_tag: str,
    center_tag: str,
    environment: dict[str, str],
    gate_dir: Path,
) -> dict[str, str]:
    run(
        ["podman", "build", "--pull=never", "--tag", simulator_tag, "--file", "simulator/Dockerfile", "."],
        ROOT,
        environment,
        gate_dir / "logs/simulator-image-build.log",
        timeout=1200,
    )
    run(
        ["podman", "build", "--pull=never", "--tag", center_tag, "--file", "CenterRuntime.Dockerfile", "."],
        ROOT,
        environment,
        gate_dir / "logs/center-image-build.log",
        timeout=1200,
    )
    return {
        "simulator": inspect_image(simulator_tag, environment),
        "centerRuntime": inspect_image(center_tag, environment),
        "postgres": POSTGRES_IMAGE,
    }


def run_virtual(
    gate_id: str,
    environment: dict[str, str],
    gate_dir: Path,
    slice4: dict[str, object],
    postal_gate: dict[str, object],
    build: dict[str, object],
) -> Path:
    run_id = f"{gate_id}-acceptance-matrix-virtual"
    observations = gate_dir / "observations" / f"{run_id}.json"
    run(
        [
            "dotnet",
            "run",
            "--project",
            "tests/Slice5Evidence/Slice5Evidence.csproj",
            "--no-build",
            "--",
            "--scenario",
            str(CATALOG),
            "--output",
            str(observations),
        ],
        ROOT,
        environment,
        gate_dir / "logs/virtual-executor.log",
        timeout=180,
    )
    bundle = ROOT / "artifacts/simulation" / run_id
    write_bundle(
        bundle,
        CATALOG,
        observations,
        run_id,
        "test-only-transactional-port",
        slice4,
        postal_gate,
        build,
    )
    validate_bundle(bundle)
    print(f"virtual run={run_id}")
    return bundle


def run_compose(
    gate_id: str,
    simulator_tag: str,
    center_tag: str,
    environment: dict[str, str],
    gate_dir: Path,
    slice4: dict[str, object],
    postal_gate: dict[str, object],
    build: dict[str, object],
) -> Path:
    run_id = f"{gate_id}-sim-001-compose"
    project = f"cpl-slice5-{os.getpid()}"
    observations_directory = gate_dir / "observations"
    observations_directory.chmod(0o777)
    compose_environment = environment | {
        "SIM_RUN_ID": run_id,
        "SIM_CONTROL_TOKEN": secrets.token_urlsafe(32),
        "SIMULATOR_IMAGE": simulator_tag,
        "CENTER_IMAGE": center_tag,
        "SLICE5_OBSERVATIONS_DIR": str(observations_directory.resolve()),
    }
    base = ["podman", "compose", "-p", project, "-f", str(COMPOSE)]
    try:
        run(
            [
                *base,
                "up",
                "-d",
                "--no-deps",
                "postgres",
                "postgres-check-db",
                "plant",
                "postal",
                "xray",
                "matrix",
                "registration",
                "customs",
            ],
            ROOT,
            compose_environment,
            gate_dir / "logs/compose-up.log",
            timeout=900,
        )
        wait_for_postgres(
            base,
            compose_environment,
            gate_dir / "logs/postgres-ready.log",
            "postgres",
            "center_runtime",
        )
        wait_for_postgres(
            base,
            compose_environment,
            gate_dir / "logs/postgres-check-ready.log",
            "postgres-check-db",
            "center_runtime_checks",
        )
        run(
            [*base, "run", "--rm", "--no-deps", "migrator"],
            ROOT,
            compose_environment,
            gate_dir / "logs/migrator.log",
            timeout=180,
        )
        run(
            [*base, "run", "--rm", "--no-deps", "postgres-check-migrator"],
            ROOT,
            compose_environment,
            gate_dir / "logs/postgres-check-migrator.log",
            timeout=180,
        )
        run(
            [*base, "run", "--rm", "--no-deps", "plan-import"],
            ROOT,
            compose_environment,
            gate_dir / "logs/plan-import.log",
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
            timeout=180,
        )
        run(
            [*base, "run", "--rm", "--no-deps", "slice5-projection-reader"],
            ROOT,
            compose_environment,
            gate_dir / "logs/slice5-projection-reader.log",
            timeout=180,
        )
        run(
            [*base, "stop", "center-runtime"],
            ROOT,
            compose_environment,
            gate_dir / "logs/center-stop.log",
            timeout=120,
        )
        run(
            [*base, "run", "--rm", "--no-deps", "postgres-check"],
            ROOT,
            compose_environment,
            gate_dir / "logs/postgres-check.log",
            timeout=900,
        )
        observations = observations_directory / f"{run_id}.json"
        if not observations.is_file():
            raise Slice5Failure("Compose projection reader did not produce PostgreSQL observations")
        bundle = ROOT / "artifacts/simulation" / run_id
        write_bundle(
            bundle,
            CATALOG,
            observations,
            run_id,
            "compose-postgresql-and-protocol-peers",
            slice4,
            postal_gate,
            build,
        )
        for source in gate_dir.glob("logs/*.log"):
            if source.name in {
                "compose-up.log",
                "postgres-ready.log",
                "postgres-check-ready.log",
                "migrator.log",
                "postgres-check-migrator.log",
                "plan-import.log",
                "center-start.log",
                "center-live.log",
                "scenario-coordinator.log",
                "slice5-projection-reader.log",
                "postgres-check.log",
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
            timeout=240,
        )


def compare_narrow_projection(virtual: Path, compose: Path) -> None:
    virtual_projection = read_json(virtual / "run-manifest.json")["projectedOutcome"]
    compose_projection = read_json(compose / "run-manifest.json")["projectedOutcome"]
    virtual_narrow = {name: virtual_projection.get(name) for name in NARROW_PROJECTION_FIELDS}
    compose_narrow = {name: compose_projection.get(name) for name in NARROW_PROJECTION_FIELDS}
    if virtual_narrow != compose_narrow:
        raise Slice5Failure(
            "virtual and Compose durable postal projections differ: "
            f"virtual={virtual_narrow} compose={compose_narrow}"
        )


def build_provenance(
    go: str,
    environment: dict[str, str],
    image_ids: dict[str, str],
) -> dict[str, object]:
    dotnet_sdk = subprocess.run(
        ["dotnet", "--version"],
        cwd=ROOT,
        env=environment,
        text=True,
        stdout=subprocess.PIPE,
        check=True,
    ).stdout.strip()
    go_version = subprocess.run(
        [go, "env", "GOVERSION"],
        cwd=SIMULATOR,
        env=environment,
        text=True,
        stdout=subprocess.PIPE,
        check=True,
    ).stdout.strip()
    tree_digest, source_count = source_tree_digest(ROOT)
    profiles = sorted((ROOT / "contracts/simulation").glob("synthetic-*-v*.json"))
    schemas = [
        *sorted((ROOT / "contracts/simulation/schema").glob("*.json")),
        *sorted((ROOT / "contracts/postal/schema").glob("*.json")),
        *sorted((ROOT / "contracts/postal/golden").glob("*.json")),
    ]
    plan_inputs = sorted((ROOT / "contracts/postal/fixtures").glob("*.json"))
    container_inputs = [ROOT / "CenterRuntime.Dockerfile", ROOT / "simulator/Dockerfile", COMPOSE]
    return {
        "gitCommit": git_commit(ROOT),
        "dirty": is_dirty(ROOT),
        "sourceTreeDigest": tree_digest,
        "sourceFileCount": source_count,
        "dotnetSdk": dotnet_sdk,
        "go": go_version,
        "profilesDigest": digest_paths(ROOT, profiles),
        "schemasDigest": digest_paths(ROOT, schemas),
        "planInputsDigest": digest_paths(ROOT, plan_inputs),
        "containerImages": image_ids,
        "containerImagesDigest": value_digest(*(image_ids[name] for name in sorted(image_ids))),
        "containerInputsDigest": value_digest(digest_paths(ROOT, container_inputs), POSTGRES_IMAGE),
        "toolchainDigest": value_digest(dotnet_sdk, go_version, file_digest(ROOT / "global.json")),
        "postgresImage": POSTGRES_IMAGE,
    }


def write_gate_manifest(
    gate_dir: Path,
    gate_id: str,
    status: str,
    slice4: dict[str, object],
    postal_gate: dict[str, object],
    runs: list[Path],
    build: dict[str, object],
    error: str | None = None,
) -> None:
    value = {
        "gateId": gate_id,
        "status": status,
        "slice4Prerequisite": slice4,
        "postalGateSPrerequisite": postal_gate,
        "slice5RunIds": [path.name for path in runs],
        "buildAndProfileProvenance": build,
        "gitCommit": build.get("gitCommit"),
        "dirty": build.get("dirty"),
        "sourceTreeDigest": build.get("sourceTreeDigest"),
        "profilesDigest": build.get("profilesDigest"),
        "schemasDigest": build.get("schemasDigest"),
        "containerImagesDigest": build.get("containerImagesDigest"),
        "toolchainDigest": build.get("toolchainDigest"),
        "claimsLimitedTo": "DP2 release through physically confirmed planned or exception postal sorting",
        "excludedClaims": [
            "SQ-005 bulk exchange",
            "EDI",
            "Independent Control",
            "retrieval execution",
            "dispatch or inter-centre custody",
            "production protocol compatibility or hardware safety",
        ],
    }
    if error is not None:
        value["error"] = error
    write_json(gate_dir / "gate-manifest.json", value)
    (gate_dir / "summary.md").write_text(
        f"# Slice 5 gate {gate_id}\n\nStatus: `{status}`. Evidence is limited to DP2 release, "
        "postal recognition, local pinned plan selection, owner-fenced controller/plant handoff, "
        "physical route readback, and controller clear. SQ-005 remains queued.\n",
        encoding="utf-8",
    )


def reported_value(log: Path, name: str) -> str:
    match = re.search(rf"^{re.escape(name)}=(\S+)$", log.read_text(encoding="utf-8"), re.MULTILINE)
    if match is None:
        raise Slice5Failure(f"prerequisite did not report {name}")
    return match.group(1)


def require_source_digest(expected: str, actual: object, subject: str) -> None:
    if actual != expected:
        raise Slice5Failure(f"{subject} sourceTreeDigest differs from the Slice 5 source tree")


def inspect_image(tag: str, environment: dict[str, str]) -> str:
    result = subprocess.run(
        ["podman", "image", "inspect", "--format", "{{.Id}}", tag],
        cwd=ROOT,
        env=environment,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    )
    image_id = result.stdout.strip()
    if not image_id:
        raise Slice5Failure(f"container image {tag} has no immutable ID")
    return image_id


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
    raise Slice5Failure(f"{subject} did not become ready for the Slice 5 Compose lane")


def resolve_go(value: str | None) -> tuple[str, tempfile.TemporaryDirectory[str] | None]:
    if value:
        candidate = Path(value)
        return (str(candidate.resolve()) if candidate.exists() else value, None)
    if shutil.which("podman") is None:
        raise Slice5Failure("Go is not on PATH and Podman is unavailable")
    temporary = tempfile.TemporaryDirectory(prefix="cpl-slice5-go-")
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
    go = destination / "bin/go"
    if result.returncode != 0 or not go.is_file():
        temporary.cleanup()
        raise Slice5Failure(f"Podman could not provide Go 1.26.12: {result.stdout}")
    return str(go), temporary


def run(
    command: list[str],
    cwd: Path,
    environment: dict[str, str],
    log: Path,
    timeout: int,
) -> None:
    result = run_unchecked(command, cwd, environment, log, timeout)
    if result.returncode != 0:
        tail = "\n".join(log.read_text(encoding="utf-8").splitlines()[-60:])
        raise Slice5Failure(f"command exited {result.returncode}: {' '.join(command)}\n{tail}")


def run_unchecked(
    command: list[str],
    cwd: Path,
    environment: dict[str, str],
    log: Path,
    timeout: int,
) -> subprocess.CompletedProcess[str]:
    log.parent.mkdir(parents=True, exist_ok=True)
    print("+", " ".join(command))
    with log.open("w", encoding="utf-8") as stream:
        return subprocess.run(
            command,
            cwd=cwd,
            env=environment,
            text=True,
            stdout=stream,
            stderr=subprocess.STDOUT,
            timeout=timeout,
            check=False,
        )


def read_json(path: Path) -> dict[str, object]:
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path: Path, value: object) -> None:
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")


if __name__ == "__main__":
    raise SystemExit(main())
