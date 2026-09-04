#!/usr/bin/env python3
"""Reject high-confidence secrets and private evidence from the tree and history."""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path, PurePosixPath


ROOT = Path(__file__).resolve().parents[1]
FORBIDDEN_SUFFIXES = {
    ".bak",
    ".dmp",
    ".key",
    ".p12",
    ".pfx",
    ".pcap",
    ".pcapng",
    ".pem",
}
SECRET_PATTERNS = (
    ("private-key material", re.compile(rb"-----BEGIN [A-Z0-9 ]*PRIVATE KEY-----")),
    ("AWS access key", re.compile(rb"\b(?:AKIA|ASIA)[A-Z0-9]{16}\b")),
    ("GitHub token", re.compile(rb"\bgh[oprsu]_[A-Za-z0-9]{36,255}\b")),
    (
        "GitHub fine-grained token",
        re.compile(rb"\bgithub_pat_[A-Za-z0-9_]{82,255}\b"),
    ),
    ("Slack token", re.compile(rb"\bxox[baprs]-[A-Za-z0-9-]{20,255}\b")),
)


def source_paths() -> list[Path]:
    output = subprocess.run(
        ["git", "ls-files", "-z", "--cached", "--others", "--exclude-standard"],
        cwd=ROOT,
        check=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
    ).stdout
    return [
        ROOT / value.decode("utf-8", errors="strict")
        for value in output.split(b"\0")
        if value
    ]


def historical_blobs() -> dict[str, set[str]]:
    objects = subprocess.run(
        ["git", "rev-list", "--objects", "--all"],
        cwd=ROOT,
        check=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
    ).stdout
    checked = subprocess.run(
        ["git", "cat-file", "--batch-check=%(objecttype) %(objectname) %(rest)"],
        cwd=ROOT,
        check=True,
        input=objects,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
    ).stdout.decode("utf-8", errors="strict")
    blobs: dict[str, set[str]] = {}
    for line in checked.splitlines():
        fields = line.split(" ", 2)
        if len(fields) == 3 and fields[0] == "blob" and fields[2]:
            blobs.setdefault(fields[1], set()).add(fields[2])
    return blobs


def has_forbidden_path(path: str) -> bool:
    parsed = PurePosixPath(path)
    lowered = parsed.name.lower()
    forbidden_environment = lowered == ".env" or (
        lowered.startswith(".env.") and lowered != ".env.example"
    )
    return parsed.suffix.lower() in FORBIDDEN_SUFFIXES or forbidden_environment


def scan_content(label: str, content: bytes, errors: list[str]) -> None:
    if b"\0" in content:
        return
    for description, pattern in SECRET_PATTERNS:
        if pattern.search(content):
            errors.append(f"{label}: contains {description}")


def main() -> int:
    errors: list[str] = []
    paths = source_paths()
    for path in paths:
        relative = path.relative_to(ROOT).as_posix()
        if has_forbidden_path(relative):
            errors.append(f"{relative}: forbidden private evidence or credential file type")
            continue
        try:
            content = (
                os.readlink(path).encode("utf-8")
                if path.is_symlink()
                else path.read_bytes()
            )
        except OSError as error:
            errors.append(f"{relative}: cannot inspect tracked file: {error}")
            continue
        scan_content(relative, content, errors)

    blobs = historical_blobs()
    for object_id, historical_paths in blobs.items():
        for historical_path in historical_paths:
            if has_forbidden_path(historical_path):
                errors.append(
                    f"history {object_id[:12]} {historical_path}: "
                    "forbidden private evidence or credential file type"
                )
        content = subprocess.run(
            ["git", "cat-file", "blob", object_id],
            cwd=ROOT,
            check=True,
            stdout=subprocess.PIPE,
            stderr=subprocess.PIPE,
        ).stdout
        representative = min(historical_paths)
        scan_content(f"history {object_id[:12]} {representative}", content, errors)

    if errors:
        for error in errors:
            print(f"ERROR: {error}")
        return 1
    print(
        f"Repository safety check passed for {len(paths)} source files "
        f"and {len(blobs)} historical blobs."
    )
    return 0


if __name__ == "__main__":
    sys.exit(main())
