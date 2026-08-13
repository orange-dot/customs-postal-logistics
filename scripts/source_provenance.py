#!/usr/bin/env python3
"""Stable source-tree and prerequisite provenance for acceptance gates."""

from __future__ import annotations

import hashlib
import os
import stat
import subprocess
from pathlib import Path
from typing import Iterable


class ProvenanceError(RuntimeError):
    pass


def git_commit(root: Path) -> str:
    return _git(root, "rev-parse", "HEAD").strip()


def is_dirty(root: Path) -> bool:
    return bool(_git(root, "status", "--porcelain=v1", "--untracked-files=normal").strip())


def source_tree_digest(root: Path) -> tuple[str, int]:
    """Hash tracked plus non-ignored untracked source bytes and their executable mode."""

    names = _git_bytes(
        root,
        "ls-files",
        "-z",
        "--cached",
        "--others",
        "--exclude-standard",
    ).split(b"\0")
    paths = sorted((name for name in names if name), key=lambda value: value)
    tracked_modes = _tracked_modes(root)
    digest = hashlib.sha256()
    counted = 0
    for encoded_path in paths:
        relative = encoded_path.decode("utf-8", errors="strict")
        path = root / relative
        if not path.exists() and not path.is_symlink():
            raise ProvenanceError(f"source path disappeared while hashing: {relative}")
        mode = tracked_modes.get(relative, _filesystem_mode(path))
        data = _path_bytes(path, mode)
        digest.update(mode.encode("ascii"))
        digest.update(b"\0")
        digest.update(encoded_path)
        digest.update(b"\0")
        digest.update(len(data).to_bytes(8, "big"))
        digest.update(data)
        counted += 1
    return digest.hexdigest(), counted


def digest_paths(root: Path, paths: Iterable[Path]) -> str:
    digest = hashlib.sha256()
    for path in sorted(paths, key=lambda value: value.as_posix().encode("utf-8")):
        relative = path.relative_to(root).as_posix()
        data = path.read_bytes()
        digest.update(relative.encode("utf-8"))
        digest.update(b"\0")
        digest.update(len(data).to_bytes(8, "big"))
        digest.update(data)
    return digest.hexdigest()


def file_digest(path: Path) -> str:
    return hashlib.sha256(path.read_bytes()).hexdigest()


def value_digest(*values: str) -> str:
    digest = hashlib.sha256()
    for value in values:
        encoded = value.encode("utf-8")
        digest.update(len(encoded).to_bytes(8, "big"))
        digest.update(encoded)
    return digest.hexdigest()


def _tracked_modes(root: Path) -> dict[str, str]:
    result: dict[str, str] = {}
    records = _git_bytes(root, "ls-files", "-s", "-z").split(b"\0")
    for record in records:
        if not record:
            continue
        header, encoded_path = record.split(b"\t", 1)
        mode = header.split(b" ", 1)[0].decode("ascii")
        result[encoded_path.decode("utf-8", errors="strict")] = mode
    return result


def _filesystem_mode(path: Path) -> str:
    metadata = path.lstat()
    if stat.S_ISLNK(metadata.st_mode):
        return "120000"
    if not stat.S_ISREG(metadata.st_mode):
        raise ProvenanceError(f"unsupported untracked source type: {path}")
    return "100755" if metadata.st_mode & stat.S_IXUSR else "100644"


def _path_bytes(path: Path, mode: str) -> bytes:
    if mode == "120000":
        return os.readlink(path).encode("utf-8")
    if mode == "160000":
        raise ProvenanceError(f"gitlink source hashing is not supported: {path}")
    return path.read_bytes()


def _git(root: Path, *arguments: str) -> str:
    return subprocess.run(
        ["git", *arguments],
        cwd=root,
        text=True,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    ).stdout


def _git_bytes(root: Path, *arguments: str) -> bytes:
    return subprocess.run(
        ["git", *arguments],
        cwd=root,
        stdout=subprocess.PIPE,
        stderr=subprocess.PIPE,
        check=True,
    ).stdout
