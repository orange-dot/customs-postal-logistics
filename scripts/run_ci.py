#!/usr/bin/env python3
"""Run the fast, container-free CI quality lane and record its evidence."""

from __future__ import annotations

import json
import os
import shutil
import subprocess
import sys
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from source_provenance import git_commit, is_dirty, source_tree_digest


ROOT = Path(__file__).resolve().parents[1]
SIMULATOR = ROOT / "simulator"
DOTNET_VERSION = "11.0.100-preview.7.26381.103"
GO_VERSION = "go1.26.8"
GOVULNCHECK_VERSION = "v1.7.0"


class CiFailure(RuntimeError):
    pass


def main() -> int:
    run_id = "ci-quality-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    run_dir = ROOT / "artifacts" / "ci" / run_id
    log_dir = run_dir / "logs"
    log_dir.mkdir(parents=True)
    started_at = datetime.now(UTC)
    digest, file_count = source_tree_digest(ROOT)
    commands: list[dict[str, Any]] = []
    environment = os.environ.copy()
    environment.update(
        {
            "GOCACHE": str(ROOT / "artifacts/.cache/go-build"),
            "CCACHE_DIR": str(ROOT / "artifacts/.cache/ccache"),
            "DOTNET_CLI_TELEMETRY_OPTOUT": "1",
            "DOTNET_NOLOGO": "1",
        }
    )
    status = "fail"
    error: str | None = None
    try:
        go = require_tool("go")
        gofmt = require_tool("gofmt")
        require_tool("dotnet")
        dotnet_log = run(
            "dotnet-version",
            ["dotnet", "--version"],
            ROOT,
            environment,
            log_dir,
            commands,
        )
        if dotnet_log.read_text(encoding="utf-8").strip() != DOTNET_VERSION:
            raise CiFailure(f"CI requires .NET SDK {DOTNET_VERSION}")
        go_log = run(
            "go-version",
            [go, "env", "GOVERSION"],
            SIMULATOR,
            environment,
            log_dir,
            commands,
        )
        if go_log.read_text(encoding="utf-8").strip() != GO_VERSION:
            raise CiFailure(f"CI requires {GO_VERSION}")

        checks: list[tuple[str, list[str], Path]] = [
            ("tool-restore", ["dotnet", "tool", "restore"], ROOT),
            (
                "slopwatch",
                [
                    "dotnet", "tool", "run", "slopwatch", "analyze",
                    "--directory", ".", "--baseline", ".slopwatch/baseline.json",
                    "--fail-on", "warning",
                ],
                ROOT,
            ),
            ("docs", [sys.executable, "scripts/validate_docs.py"], ROOT),
            ("repository-safety", [sys.executable, "scripts/check_repository_safety.py"], ROOT),
            ("fixture-safety", [sys.executable, "scripts/check_public_safety.py"], ROOT),
            ("contract-drift", [sys.executable, "scripts/check_contract_drift.py"], ROOT),
            ("locked-restore", ["dotnet", "restore", "CustomsPostalLogistics.sln", "--locked-mode"], ROOT),
            (
                "nuget-vulnerabilities",
                [
                    "dotnet", "package", "list", "--project", "CustomsPostalLogistics.sln",
                    "--vulnerable", "--include-transitive", "--no-restore", "--format", "json",
                ],
                ROOT,
            ),
            ("build", ["dotnet", "build", "CustomsPostalLogistics.sln", "-m:1", "--no-restore"], ROOT),
            (
                "ef-pending-model",
                [
                    "dotnet", "tool", "run", "dotnet-ef", "migrations",
                    "has-pending-model-changes", "--project",
                    "src/CenterRuntime.Postgres/CenterRuntime.Postgres.csproj",
                    "--startup-project",
                    "src/CenterRuntime.DatabaseMigrator/CenterRuntime.DatabaseMigrator.csproj",
                    "--no-build",
                ],
                ROOT,
            ),
            ("architecture", dotnet_check("ArchitectureChecks"), ROOT),
            ("line-handling", dotnet_check("LineHandlingChecks"), ROOT),
            ("xray", dotnet_check("XrayChecks"), ROOT),
            ("slice4", dotnet_check("Slice4Checks"), ROOT),
            ("postal-sorting", dotnet_check("PostalSortingChecks"), ROOT),
            (
                "gofmt",
                [
                    gofmt,
                    "-l",
                    *sorted(
                        str(path.relative_to(SIMULATOR))
                        for path in SIMULATOR.rglob("*.go")
                    ),
                ],
                SIMULATOR,
            ),
            ("go-test", [go, "test", "./..."], SIMULATOR),
            ("go-race", [go, "test", "-race", "./..."], SIMULATOR),
            ("go-vet", [go, "vet", "./..."], SIMULATOR),
            (
                "govulncheck",
                [
                    go,
                    "run",
                    f"golang.org/x/vuln/cmd/govulncheck@{GOVULNCHECK_VERSION}",
                    "-show",
                    "verbose",
                    "./...",
                ],
                SIMULATOR,
            ),
        ]
        for name, command, directory in checks:
            log = run(name, command, directory, environment, log_dir, commands)
            if name == "gofmt" and log.read_text(encoding="utf-8").strip():
                raise CiFailure("Go sources are not gofmt-clean")
            if name == "nuget-vulnerabilities":
                reject_nuget_vulnerabilities(log)

        expect_host_rejection(
            "production-isolation",
            environment
            | {
                "CPL_ENVIRONMENT": "production",
                "CPL_CENTER_PROFILE": "synthetic-integrated-postal-line-v3",
                "CPL_CUSTOMS_READER_CREDENTIAL": "simulation-only",
                "CENTER_RUNTIME_POSTGRES": "Host=unreachable",
            },
            "simulation-only",
            log_dir,
            commands,
        )
        no_database = environment | {
            "CPL_ENVIRONMENT": "simulation",
            "CPL_CENTER_PROFILE": "synthetic-integrated-postal-line-v3",
            "CPL_XRAY_PROTOCOL_VERSION": "2",
            "CPL_CUSTOMS_READER_CREDENTIAL": "simulation-only",
        }
        no_database.pop("CENTER_RUNTIME_POSTGRES", None)
        expect_host_rejection(
            "no-database-fallback",
            no_database,
            "no runtime fallback exists",
            log_dir,
            commands,
        )
        final_digest, final_file_count = source_tree_digest(ROOT)
        if (final_digest, final_file_count) != (digest, file_count):
            raise CiFailure("source tree changed while the CI quality lane was running")
        status = "pass"
        print(f"CI QUALITY PASS run={run_id}")
        return 0
    except (CiFailure, OSError, subprocess.SubprocessError) as failure:
        error = str(failure)
        print(f"CI QUALITY FAIL: {failure}", file=sys.stderr)
        return 1
    finally:
        summary: dict[str, Any] = {
            "runId": run_id,
            "status": status,
            "startedAt": started_at.isoformat().replace("+00:00", "Z"),
            "finishedAt": datetime.now(UTC).isoformat().replace("+00:00", "Z"),
            "gitCommit": git_commit(ROOT),
            "dirty": is_dirty(ROOT),
            "sourceTreeDigest": digest,
            "sourceFileCount": file_count,
            "toolchain": {"dotnetSdk": DOTNET_VERSION, "go": GO_VERSION},
            "commands": commands,
        }
        if error is not None:
            summary["error"] = error
        (run_dir / "ci-summary.json").write_text(
            json.dumps(summary, indent=2) + "\n",
            encoding="utf-8",
        )
        print(f"artifacts={run_dir}")


def dotnet_check(project: str) -> list[str]:
    return [
        "dotnet", "run", "--project", f"tests/{project}/{project}.csproj", "--no-build",
    ]


def require_tool(name: str) -> str:
    path = shutil.which(name)
    if path is None:
        raise CiFailure(f"required tool is not available: {name}")
    return path


def reject_nuget_vulnerabilities(log: Path) -> None:
    try:
        result = json.loads(log.read_text(encoding="utf-8"))
    except json.JSONDecodeError as error:
        raise CiFailure(f"NuGet vulnerability output is not valid JSON: {error}") from error

    problems = result.get("problems", [])
    if problems:
        raise CiFailure(f"NuGet vulnerability audit reported problems: {problems}")

    vulnerable_packages: list[str] = []

    def collect(value: object) -> None:
        if isinstance(value, dict):
            vulnerabilities = value.get("vulnerabilities")
            if isinstance(vulnerabilities, list) and vulnerabilities:
                vulnerable_packages.append(str(value.get("id", "unknown-package")))
            for nested in value.values():
                collect(nested)
        elif isinstance(value, list):
            for nested in value:
                collect(nested)

    collect(result.get("projects", []))
    if vulnerable_packages:
        packages = ", ".join(sorted(set(vulnerable_packages)))
        raise CiFailure(f"NuGet vulnerability audit found vulnerable packages: {packages}")


def run(
    name: str,
    command: list[str],
    directory: Path,
    environment: dict[str, str],
    log_dir: Path,
    commands: list[dict[str, Any]],
    *,
    timeout: int = 600,
) -> Path:
    log = log_dir / f"{len(commands) + 1:02d}-{name}.log"
    print("+ " + " ".join(command), flush=True)
    with log.open("w", encoding="utf-8") as stream:
        result = subprocess.run(
            command,
            cwd=directory,
            env=environment,
            text=True,
            stdout=stream,
            stderr=subprocess.STDOUT,
            timeout=timeout,
            check=False,
        )
    commands.append(
        {
            "name": name,
            "command": command,
            "workingDirectory": str(directory.relative_to(ROOT) or Path(".")),
            "exitCode": result.returncode,
            "log": str(log.relative_to(ROOT)),
        }
    )
    if result.returncode != 0:
        print(log.read_text(encoding="utf-8")[-12000:], file=sys.stderr)
        raise CiFailure(f"{name} failed with exit code {result.returncode}; see {log.relative_to(ROOT)}")
    return log


def expect_host_rejection(
    name: str,
    environment: dict[str, str],
    expected_text: str,
    log_dir: Path,
    commands: list[dict[str, Any]],
) -> None:
    command = [
        "dotnet", "run", "--project",
        "src/CenterRuntime.Host/CenterRuntime.Host.csproj", "--no-build",
    ]
    log = log_dir / f"{len(commands) + 1:02d}-{name}.log"
    print("+ " + " ".join(command) + " (expected rejection)", flush=True)
    with log.open("w", encoding="utf-8") as stream:
        result = subprocess.run(
            command,
            cwd=ROOT,
            env=environment,
            text=True,
            stdout=stream,
            stderr=subprocess.STDOUT,
            timeout=30,
            check=False,
        )
    output = log.read_text(encoding="utf-8")
    passed = result.returncode != 0 and expected_text in output
    commands.append(
        {
            "name": name,
            "command": command,
            "workingDirectory": ".",
            "exitCode": result.returncode,
            "expectedRejection": expected_text,
            "status": "pass" if passed else "fail",
            "log": str(log.relative_to(ROOT)),
        }
    )
    if not passed:
        raise CiFailure(f"{name} did not fail closed as expected; see {log.relative_to(ROOT)}")


if __name__ == "__main__":
    sys.exit(main())
