#!/usr/bin/env python3
"""Build digest-pinned images, emit SBOMs, and reject high-risk CVEs."""

from __future__ import annotations

import json
import re
import shutil
import subprocess
import sys
from datetime import UTC, datetime
from pathlib import Path
from typing import Any


ROOT = Path(__file__).resolve().parents[1]
SYFT_IMAGE = (
    "docker.io/anchore/syft:v1.51.1@"
    "sha256:95fe0835e5bebc6f8b1f8acef68d47d63d594ef4c0f25c097ff853b23cbac74c"
)
GRYPE_IMAGE = (
    "docker.io/anchore/grype:v0.118.0@"
    "sha256:8a93fc48da96bd6ec5981279d099b69de11541dc68fdf222fb9161f8ff284af7"
)
FROM_PATTERN = re.compile(r"^FROM\s+(?P<image>\S+)", re.MULTILINE | re.IGNORECASE)
DIGEST_PATTERN = re.compile(r"@sha256:[0-9a-f]{64}(?:\s|$)")


class ContainerSecurityFailure(RuntimeError):
    pass


def main() -> int:
    run_id = "container-security-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    run_dir = ROOT / "artifacts" / "security" / run_id
    logs = run_dir / "logs"
    grype_cache = ROOT / "artifacts" / ".cache" / "grype"
    run_dir.mkdir(parents=True)
    logs.mkdir()
    grype_cache.mkdir(parents=True, exist_ok=True)
    commands: list[dict[str, Any]] = []
    status = "fail"
    error: str | None = None
    images = {
        "center-runtime": (ROOT / "CenterRuntime.Dockerfile", f"localhost/cpl-security-center:{run_id}"),
        "simulator": (ROOT / "simulator/Dockerfile", f"localhost/cpl-security-simulator:{run_id}"),
    }

    try:
        require_tool("podman")
        for dockerfile, _ in images.values():
            require_digest_pins(dockerfile)

        image_ids: dict[str, str] = {}
        for name, (dockerfile, tag) in images.items():
            run(
                f"build-{name}",
                [
                    "podman", "build", "--pull=missing", "--tag", tag,
                    "--file", str(dockerfile.relative_to(ROOT)), ".",
                ],
                logs,
                commands,
                timeout=1800,
            )
            image_ids[name] = output(
                ["podman", "image", "inspect", "--format", "{{.Id}}", tag]
            ).strip()
            archive = run_dir / f"{name}.oci.tar"
            run(
                f"save-{name}",
                ["podman", "save", "--format", "oci-archive", "--output", str(archive), tag],
                logs,
                commands,
                timeout=600,
            )
            run(
                f"sbom-{name}",
                [
                    "podman", "run", "--rm", "--network=none",
                    "--volume", f"{run_dir}:/work:Z",
                    SYFT_IMAGE,
                    f"oci-archive:/work/{archive.name}",
                    "--output", f"cyclonedx-json=/work/{name}.cdx.json",
                ],
                logs,
                commands,
                timeout=600,
            )
            run(
                f"scan-{name}",
                [
                    "podman", "run", "--rm",
                    "--volume", f"{run_dir}:/work:Z",
                    "--volume", f"{grype_cache}:/cache:Z",
                    "--env", "GRYPE_DB_CACHE_DIR=/cache",
                    GRYPE_IMAGE,
                    f"sbom:/work/{name}.cdx.json",
                    "--fail-on", "high",
                    "--output", "json",
                    "--file", f"/work/{name}.grype.json",
                ],
                logs,
                commands,
                timeout=900,
            )

        status = "pass"
        print(f"CONTAINER SECURITY PASS run={run_id}")
        return 0
    except (ContainerSecurityFailure, OSError, subprocess.SubprocessError) as failure:
        error = str(failure)
        print(f"CONTAINER SECURITY FAIL: {failure}", file=sys.stderr)
        return 1
    finally:
        manifest: dict[str, Any] = {
            "runId": run_id,
            "status": status,
            "syftImage": SYFT_IMAGE,
            "grypeImage": GRYPE_IMAGE,
            "commands": commands,
        }
        if "image_ids" in locals():
            manifest["images"] = image_ids
        if error is not None:
            manifest["error"] = error
        (run_dir / "manifest.json").write_text(
            json.dumps(manifest, indent=2) + "\n",
            encoding="utf-8",
        )
        print(f"artifacts={run_dir}")


def require_tool(name: str) -> str:
    path = shutil.which(name)
    if path is None:
        raise ContainerSecurityFailure(f"required tool is not available: {name}")
    return path


def require_digest_pins(dockerfile: Path) -> None:
    content = dockerfile.read_text(encoding="utf-8")
    for match in FROM_PATTERN.finditer(content):
        image = match.group("image")
        if image.lower() == "scratch":
            continue
        if DIGEST_PATTERN.search(image) is None:
            raise ContainerSecurityFailure(
                f"{dockerfile.relative_to(ROOT)} parent image is not digest-pinned: {image}"
            )


def output(command: list[str]) -> str:
    return subprocess.run(
        command,
        cwd=ROOT,
        check=True,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
    ).stdout


def run(
    name: str,
    command: list[str],
    logs: Path,
    commands: list[dict[str, Any]],
    *,
    timeout: int,
) -> None:
    log = logs / f"{len(commands) + 1:02d}-{name}.log"
    print("+ " + " ".join(command), flush=True)
    with log.open("w", encoding="utf-8") as stream:
        result = subprocess.run(
            command,
            cwd=ROOT,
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
            "exitCode": result.returncode,
            "log": str(log.relative_to(ROOT)),
        }
    )
    if result.returncode != 0:
        tail = "\n".join(log.read_text(encoding="utf-8").splitlines()[-80:])
        raise ContainerSecurityFailure(
            f"{name} exited {result.returncode}; see {log.relative_to(ROOT)}\n{tail}"
        )


if __name__ == "__main__":
    sys.exit(main())
