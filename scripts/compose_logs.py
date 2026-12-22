"""Collect container logs from a Compose project before it is removed."""

from __future__ import annotations

import subprocess
from pathlib import Path


def collect_compose_logs(project: str, directory: Path) -> None:
    """Write one timestamped log per container of the project.

    Runs while a gate cleans up, so a failure is reported and never raised: it
    must not hide the gate's own error or prevent the removal of the project.
    """
    try:
        listing = subprocess.run(
            [
                "podman", "ps", "--all",
                "--filter", f"label=com.docker.compose.project={project}",
                "--format", "{{.Names}}",
            ],
            text=True, capture_output=True, timeout=30, check=True,
        )
        directory.mkdir(parents=True, exist_ok=True)
        for name in listing.stdout.split():
            with (directory / f"{name}.log").open("w", encoding="utf-8") as stream:
                subprocess.run(
                    ["podman", "logs", "--timestamps", name],
                    stdout=stream, stderr=subprocess.STDOUT, timeout=30, check=True,
                )
    except (OSError, subprocess.SubprocessError) as error:
        print(f"container logs are incomplete: {error}")
