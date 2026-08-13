#!/usr/bin/env python3
"""Reject high-confidence secrets and private evidence from the source tree."""

from __future__ import annotations

import os
import re
import subprocess
import sys
from pathlib import Path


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


def main() -> int:
    errors: list[str] = []
    paths = source_paths()
    for path in paths:
        relative = path.relative_to(ROOT).as_posix()
        lowered = path.name.lower()
        forbidden_environment = lowered == ".env" or (
            lowered.startswith(".env.") and lowered != ".env.example"
        )
        if path.suffix.lower() in FORBIDDEN_SUFFIXES or forbidden_environment:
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
        if b"\0" in content:
            continue
        for description, pattern in SECRET_PATTERNS:
            if pattern.search(content):
                errors.append(f"{relative}: contains {description}")

    if errors:
        for error in errors:
            print(f"ERROR: {error}")
        return 1
    print(f"Repository safety check passed for {len(paths)} source files.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
