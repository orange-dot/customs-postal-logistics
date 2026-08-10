#!/usr/bin/env python3
"""Reject operational-looking values from public simulator fixtures."""

from __future__ import annotations

import ipaddress
import json
import re
import sys
from pathlib import Path


ROOT = Path(__file__).resolve().parents[1]
FIXTURE_ROOTS = (ROOT / "contracts" / "simulation", ROOT / "scenarios")
IPV4 = re.compile(r"\b(?:\d{1,3}\.){3}\d{1,3}\b")
SECRET_KEY = re.compile(
    r'"(?:api[_-]?key|password|bearer|client[_-]?secret|private[_-]?key)"\s*:',
    re.IGNORECASE,
)
ENDPOINT_KEY = re.compile(r'"(?:endpoint|host|url)"\s*:', re.IGNORECASE)
FORBIDDEN_SUFFIXES = {".pem", ".key", ".p12", ".pfx", ".pcap", ".pcapng"}


def main() -> int:
    errors: list[str] = []
    for root in FIXTURE_ROOTS:
        for path in sorted(root.rglob("*")):
            if not path.is_file():
                continue
            relative = path.relative_to(ROOT)
            if path.suffix.lower() in FORBIDDEN_SUFFIXES:
                errors.append(f"{relative}: forbidden evidence or secret file type")
                continue
            if path.suffix.lower() != ".json":
                continue
            try:
                text = path.read_text(encoding="utf-8")
                json.loads(text)
            except (OSError, UnicodeDecodeError, json.JSONDecodeError) as error:
                errors.append(f"{relative}: invalid public JSON: {error}")
                continue
            if SECRET_KEY.search(text):
                errors.append(f"{relative}: credential-shaped key is forbidden")
            if ENDPOINT_KEY.search(text):
                errors.append(f"{relative}: fixtures may not embed endpoints")
            for match in IPV4.finditer(text):
                try:
                    address = ipaddress.ip_address(match.group())
                except ValueError:
                    errors.append(f"{relative}: invalid IPv4-looking value {match.group()}")
                    continue
                if not address.is_loopback and not address.is_unspecified:
                    errors.append(f"{relative}: non-loopback address {address} is forbidden")

    if errors:
        for error in errors:
            print(f"ERROR: {error}")
        return 1
    print("Public simulator fixtures contain only synthetic, endpoint-free data.")
    return 0


if __name__ == "__main__":
    sys.exit(main())
