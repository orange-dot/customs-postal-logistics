#!/usr/bin/env python3
"""Build and execute the standalone independent-control simulator-ready gate."""

from __future__ import annotations

import argparse
import json
import os
import re
import secrets
import shutil
import signal
import subprocess
import sys
from concurrent.futures import ThreadPoolExecutor
from datetime import UTC, datetime
from pathlib import Path
from typing import Any

from source_provenance import file_digest, git_commit, is_dirty, source_tree_digest


ROOT = Path(__file__).resolve().parents[1]
SIMULATOR = ROOT / "simulator"
PROFILE = ROOT / "contracts/simulation/synthetic-independent-control-v1.json"
SCHEMA = ROOT / "contracts/simulation/schema/independent-control-scenario-v1.schema.json"
SCENARIO = ROOT / "scenarios/independent-control/SIM-017-independent-control-boundary.json"
GO_VERSION = "go1.26.12"
KEY_VARIABLE = "CPL_INDEPENDENT_CONTROL_TOKEN"
# Cases mostly wait on heartbeats, so a few run together without loading the host.
PARALLEL_CASES = 4
PARALLEL_CHECKS = 3
ASSERTS_RELEASE = re.compile(r"releas|approv|authoris|authoriz|clear|confirm|execut|accept", re.IGNORECASE)


class GateFailure(RuntimeError):
    pass


def main() -> int:
    parser = argparse.ArgumentParser(description="Execute the standalone SQ-003 simulator-ready gate.")
    parser.add_argument(
        "--go",
        default=os.environ.get("SIMULATOR_GO") or shutil.which("go"),
        help=f"path to the pinned {GO_VERSION} executable",
    )
    args = parser.parse_args()

    timestamp = datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    gate_id = f"independent-control-simulator-gate-{timestamp}"
    run_id = f"independent-control-boundary-{timestamp}"
    gate_dir = ROOT / "artifacts/independent-control-simulator-gate" / gate_id
    run_dir = ROOT / "artifacts/simulation" / run_id
    gate_dir.mkdir(parents=True)
    run_dir.mkdir(parents=True)
    print(f"gate={gate_id}")
    print(f"run={run_id}")

    summary: dict[str, Any] = {"gateId": gate_id, "simulationRunId": run_id, "status": "fail"}
    try:
        if not args.go:
            raise GateFailure(f"{GO_VERSION} is required; pass --go or set SIMULATOR_GO")
        profile = load_json(PROFILE)
        scenario = load_json(SCENARIO)
        validate_inputs(profile, scenario)
        source = source_tree_digest(ROOT)
        # The credential lives only in this process and its children.
        environment = os.environ | {
            "GOCACHE": str(ROOT / "artifacts/.cache/go-build"),
            KEY_VARIABLE: secrets.token_hex(32),
        }
        binaries = check_and_build(args.go, environment, gate_dir)
        isolation = observe_isolation(binaries, environment, gate_dir)
        passes = [
            run_cases(binaries, environment, scenario, gate_dir / f"pass-{number}")
            for number in range(1, scenario["passes"] + 1)
        ]
        invariants = judge(profile, scenario, passes, isolation)
        if source_tree_digest(ROOT) != source:
            raise GateFailure("source tree changed while the gate was running")
        failed = [item["name"] for item in invariants if item["status"] != "pass"]
        status = "fail" if failed else "pass"
        write_evidence(run_dir, run_id, status, source, args.go, binaries, profile, scenario, passes, invariants)
        summary |= {
            "status": status,
            "failedInvariants": failed,
            "evidence": str(run_dir.relative_to(ROOT)),
            "simulationManifestDigest": file_digest(run_dir / "run-manifest.json"),
            "sourceTreeDigest": source[0],
            "gitCommit": git_commit(ROOT),
            "dirty": is_dirty(ROOT),
            "claims": ["SQ-003 bounded intercept, retrieval, and cancellation subset is simulator ready"],
            "excludedClaims": profile["excludedClaims"],
        }
        if failed:
            raise GateFailure("invariants failed: " + ", ".join(failed))
        print(f"INDEPENDENT CONTROL SIMULATOR GATE PASS gate={gate_id}")
        return 0
    except (GateFailure, OSError, ValueError, subprocess.SubprocessError) as error:
        summary["status"] = "fail"
        summary["error"] = str(error)
        print(f"INDEPENDENT CONTROL SIMULATOR GATE FAIL: {error}", file=sys.stderr)
        return 1
    finally:
        write_json(gate_dir / "gate-summary.json", summary)
        print(f"artifacts={gate_dir}")


def validate_inputs(profile: dict[str, Any], scenario: dict[str, Any]) -> None:
    properties = load_json(SCHEMA)["properties"]
    if set(scenario) != set(properties):
        raise GateFailure("scenario properties differ from the schema")
    for name, rule in properties.items():
        if "const" in rule and scenario[name] != rule["const"]:
            raise GateFailure(f"scenario {name} differs from the schema constant")
    if profile.get("environment") != "simulation" or scenario["profileId"] != profile.get("profileId"):
        raise GateFailure("scenario requires the matching simulation-only profile")
    identities = [case["caseId"] for case in scenario["cases"]]
    if len(identities) != len(set(identities)):
        raise GateFailure("scenario case identities are not unique")


def check_and_build(go: str, environment: dict[str, str], gate_dir: Path) -> dict[str, Path]:
    version = run_command([go, "env", "GOVERSION"], SIMULATOR, environment, gate_dir / "logs/go-version.log")
    if version.strip() != GO_VERSION:
        raise GateFailure(f"gate requires {GO_VERSION}, found {version.strip()}")
    sources = sorted(
        str(path.relative_to(SIMULATOR))
        for pattern in ("cmd/independent*/*.go", "internal/independent*/*.go")
        for path in SIMULATOR.glob(pattern)
    )
    names = ("independentcontrold", "independent-control-probe")
    binaries = gate_dir / "bin"
    binaries.mkdir()
    build = [go, "build", "-trimpath", "-o", str(binaries), *(f"./cmd/{name}" for name in names)]
    checks = {
        "build": (build, SIMULATOR),
        "docs": ([sys.executable, "scripts/validate_docs.py"], ROOT),
        "public-safety": ([sys.executable, "scripts/check_public_safety.py"], ROOT),
        "contract-drift": ([sys.executable, "scripts/check_contract_drift.py"], ROOT),
        "gofmt": ([str(Path(go).with_name("gofmt")), "-l", *sources], SIMULATOR),
        "go-race": ([go, "test", "-race", "./..."], SIMULATOR),
        "go-test": ([go, "test", "./..."], SIMULATOR),
        "go-vet": ([go, "vet", "./..."], SIMULATOR),
    }
    with ThreadPoolExecutor(PARALLEL_CHECKS) as pool:
        futures = {
            name: pool.submit(run_command, command, directory, environment, gate_dir / f"logs/{name}.log", 300)
            for name, (command, directory) in checks.items()
        }
        output = {name: future.result() for name, future in futures.items()}
    if output["gofmt"].strip():
        raise GateFailure("independent-control Go sources are not gofmt-clean")
    return {name: binaries / name for name in names}


def observe_isolation(binaries: dict[str, Path], environment: dict[str, str], gate_dir: Path) -> list[dict[str, Any]]:
    daemon = [str(binaries["independentcontrold"]), "-profile", str(PROFILE)]
    without_key = {name: value for name, value in environment.items() if name != KEY_VARIABLE}
    attempts = (
        ("production", [*daemon, "-environment", "production"], environment, "non-production only"),
        ("missing-credential", daemon, without_key, KEY_VARIABLE),
    )
    observations = []
    for name, command, values, expected in attempts:
        log = gate_dir / f"logs/isolation-{name}.log"
        code, output = execute(command, ROOT, values, log, 10)
        observations.append({"attempt": name, "exitCode": code, "refused": code != 0 and expected in output})
    return observations


def run_cases(
    binaries: dict[str, Path], environment: dict[str, str], scenario: dict[str, Any], directory: Path
) -> dict[str, dict[str, Any]]:
    directory.mkdir()

    def run_case(case: dict[str, Any]) -> dict[str, Any]:
        return run_isolated_case(binaries, environment, case["caseId"], scenario["maxCaseSeconds"], directory)

    with ThreadPoolExecutor(PARALLEL_CASES) as pool:
        results = list(pool.map(run_case, scenario["cases"]))
    print(f"{directory.name}: {len(results)} cases executed")
    return {result["caseId"]: result for result in results}


def run_isolated_case(
    binaries: dict[str, Path], environment: dict[str, str], case_id: str, timeout: int, directory: Path
) -> dict[str, Any]:
    """Run one case against its own peer process on kernel-selected loopback ports."""
    output = directory / f"{case_id}.json"
    with (directory / f"{case_id}-peer.log").open("w", encoding="utf-8") as log:
        peer = subprocess.Popen(
            [str(binaries["independentcontrold"]), "-profile", str(PROFILE)],
            cwd=ROOT, env=environment, text=True, stdout=subprocess.PIPE, stderr=log,
        )
        try:
            ready = peer.stdout.readline()
            if not ready:
                raise GateFailure(f"{case_id}: peer exited before readiness with {peer.wait(timeout=5)}")
            addresses = json.loads(ready)
            code, text = execute(
                [
                    str(binaries["independent-control-probe"]),
                    "-profile", str(PROFILE), "-scenario", str(SCENARIO), "-case", case_id,
                    "-control-channel", addresses["control"], "-data-channel", addresses["data"],
                    "-simulation", addresses["simulation"], "-output", str(output),
                ],
                ROOT, environment, directory / f"{case_id}-probe.log", timeout,
            )
        finally:
            peer.send_signal(signal.SIGTERM)
            try:
                peer_code = peer.wait(timeout=10)
            except subprocess.TimeoutExpired:
                peer.kill()
                peer_code = peer.wait(timeout=5)
            peer.stdout.close()
    if code != 0:
        raise GateFailure(f"{case_id}: probe failed: {text.strip()}")
    if peer_code != 0:
        raise GateFailure(f"{case_id}: peer exited with {peer_code}")
    return load_json(output)


def judge(
    profile: dict[str, Any],
    scenario: dict[str, Any],
    passes: list[dict[str, dict[str, Any]]],
    isolation: list[dict[str, Any]],
) -> list[dict[str, Any]]:
    """Derive every verdict from recorded observations, never from the scenario alone."""
    cases = {case["caseId"]: case for case in scenario["cases"]}
    observed = [(cases[case_id], result) for results in passes for case_id, result in results.items()]
    violations: dict[str, list[str]] = {name: [] for name in scenario["expectedInvariants"]}

    def report(name: str, case: dict[str, Any], detail: str) -> None:
        violations[name].append(f"{case['caseId']}: {detail}")

    for case, result in observed:
        if result["projection"] != case["expectedProjection"]:
            report("observed-projections-match-the-scenario", case, json.dumps(result["projection"], sort_keys=True))
        if result["projection"]["requirements"] != result["peerRequirements"]:
            report("peer-and-probe-requirement-states-agree", case, json.dumps(result["peerRequirements"], sort_keys=True))
        for problem in unexplained_closures(result):
            report("only-an-accepted-cancellation-closes-a-requirement", case, problem)
        for problem in dead_neighbours(case, result):
            report("one-channel-loss-leaves-the-other-channel-live", case, problem)
        for problem in open_vocabulary(profile, result):
            report("observed-vocabulary-is-closed-and-asserts-no-release", case, problem)
        if result["projection"] != passes[0][case["caseId"]]["projection"]:
            report("projections-are-stable-across-passes", case, "projection differs from the first pass")

    vocabulary = [kind for channel in profile["channels"].values() for kinds in channel.values() for kind in kinds]
    vocabulary += profile["statementKinds"] + profile["requirementStates"] + profile["requestResults"]
    violations["observed-vocabulary-is-closed-and-asserts-no-release"] += [
        f"contract term {term} asserts a business or physical outcome" for term in vocabulary if ASSERTS_RELEASE.search(term)
    ]
    violations["simulator-refuses-production-and-missing-credentials"] += [
        f"{item['attempt']} was not refused" for item in isolation if not item["refused"]
    ]
    for number, results in enumerate(passes, start=1):
        covered = {topic for case_id in results for topic in cases[case_id]["covers"]}
        violations["every-required-topic-was-executed"] += [
            f"pass {number} lacks {topic}" for topic in scenario["requiredCoverage"] if topic not in covered
        ]
        violations["every-required-topic-was-executed"] += [
            f"pass {number} did not execute {case_id}" for case_id in cases if case_id not in results
        ]
    return [
        {"name": name, "status": "fail" if found else "pass", "violations": found, "evidence": "timeline.ndjson"}
        for name, found in violations.items()
    ]


def unexplained_closures(result: dict[str, Any]) -> list[str]:
    """Find requirement closures whose recorded cause is not a cancellation."""
    problems = []
    before: dict[str, str] = {}
    for event in result["timeline"]:
        after = event["peerRequirements"]
        closed = [name for name, state in after.items() if state != "Active" and before.get(name, "Active") == "Active"]
        lost = [name for name in before if name not in after]
        reopened = [name for name, state in before.items() if state != "Active" and after.get(name) == "Active"]
        operator_input = event["kind"] == "concurrent_answers" or event.get("detail", "").startswith("issue_statement: accepted")
        if closed and not operator_input:
            problems.append(f"peer closed {closed} on {event['kind']}")
        if lost or reopened:
            problems.append(f"peer lost {lost} or reopened {reopened} on {event['kind']}")
        before = after
    cancelled_by_stream = {event["cancels"] for event in result["timeline"] if event.get("cancels")}
    for event in result["timeline"]:
        for change in event.get("transitions", []):
            if change["to"] == "Active":
                continue
            if event["kind"] != "ControlStatement" or change["statementId"] not in cancelled_by_stream:
                problems.append(f"probe closed {change['statementId']} on {event['kind']}")
    return problems


def dead_neighbours(case: dict[str, Any], result: dict[str, Any]) -> list[str]:
    if "one-channel-loss" not in case["covers"]:
        return []
    for position, event in enumerate(result["timeline"]):
        if event["kind"] != "channel_ended":
            continue
        neighbour = {"control": "data", "data": "control"}[event["channel"]]
        alive = any(
            later["kind"] == "Heartbeat" and later["channel"] == neighbour for later in result["timeline"][position + 1:]
        )
        opened = result["projection"]["sessionsOpened"][neighbour]
        return [] if alive and opened == 1 else [f"{neighbour} channel did not survive {event['channel']} loss"]
    return ["no channel loss was observed"]


def open_vocabulary(profile: dict[str, Any], result: dict[str, Any]) -> list[str]:
    problems = []
    for event in result["timeline"]:
        if event["kind"] == "ControlStatement" and event["detail"] not in profile["statementKinds"]:
            problems.append(f"statement kind {event['detail']}")
        if event["kind"] == "RequestOutcome":
            answer = event["detail"].split(": ", 1)[1].split("/", 1)[0]
            if answer not in profile["requestResults"]:
                problems.append(f"request result {answer}")
        problems += [
            f"requirement state {state}" for state in event["peerRequirements"].values()
            if state not in profile["requirementStates"]
        ]
    return problems


def write_evidence(
    run_dir: Path,
    run_id: str,
    status: str,
    source: tuple[str, int],
    go: str,
    binaries: dict[str, Path],
    profile: dict[str, Any],
    scenario: dict[str, Any],
    passes: list[dict[str, dict[str, Any]]],
    invariants: list[dict[str, Any]],
) -> None:
    write_json(run_dir / "resolved-scenario.json", scenario)
    timeline = [
        {"pass": number, "caseId": case_id, **event}
        for number, results in enumerate(passes, start=1)
        for case_id, result in results.items()
        for event in result["timeline"]
    ]
    with (run_dir / "timeline.ndjson").open("w", encoding="utf-8") as stream:
        for item in timeline:
            stream.write(json.dumps(item, sort_keys=True, separators=(",", ":")) + "\n")
    write_json(run_dir / "projections.json", [
        {case_id: result["projection"] for case_id, result in results.items()} for results in passes
    ])
    write_json(run_dir / "invariants.json", invariants)
    write_json(run_dir / "metrics.json", {
        "passes": len(passes),
        "casesPerPass": len(scenario["cases"]),
        "timelineEvents": len(timeline),
        "passedInvariants": sum(item["status"] == "pass" for item in invariants),
        "failedInvariants": sum(item["status"] != "pass" for item in invariants),
    })
    write_json(run_dir / "run-manifest.json", {
        "simulationRunId": run_id,
        "evidenceModel": "execution-backed-v1",
        "status": status,
        "scenarioId": scenario["scenarioId"],
        "profileId": profile["profileId"],
        "clockMode": scenario["clockMode"],
        "lane": "protocol-conformance",
        "gitCommit": git_commit(ROOT),
        "dirty": is_dirty(ROOT),
        "sourceTreeDigest": source[0],
        "sourceFileCount": source[1],
        "profileDigest": file_digest(PROFILE),
        "schemaDigest": file_digest(SCHEMA),
        "scenarioDigest": file_digest(SCENARIO),
        "toolchain": {"go": GO_VERSION},
        "binaryDigests": {name: file_digest(path) for name, path in binaries.items()},
        "claims": profile["claims"],
        "excludedClaims": profile["excludedClaims"],
    })
    (run_dir / "summary.md").write_text(
        "# Independent Control Boundary Evidence\n\n"
        f"- Baseline: `{scenario['scenarioId']}` against `{profile['profileId']}`, peer and probe only.\n"
        f"- Result: {status}; see `invariants.json` and `projections.json`.\n"
        "- Unknowns: production protocol compatibility, Center Runtime composition, physical interception or "
        "retrieval, customs release, and production timing. None of these was exercised.\n",
        encoding="utf-8",
    )


def run_command(
    command: list[str], directory: Path, environment: dict[str, str], log_path: Path, timeout: int = 120
) -> str:
    code, output = execute(command, directory, environment, log_path, timeout)
    if code != 0:
        tail = "\n".join(output.splitlines()[-40:])
        raise GateFailure(f"command exited {code}: {' '.join(command)}\n{tail}")
    return output


def execute(
    command: list[str], directory: Path, environment: dict[str, str], log_path: Path, timeout: int
) -> tuple[int, str]:
    log_path.parent.mkdir(parents=True, exist_ok=True)
    with log_path.open("w", encoding="utf-8") as log:
        result = subprocess.run(
            command, cwd=directory, env=environment, stdout=log, stderr=subprocess.STDOUT, timeout=timeout, check=False
        )
    return result.returncode, log_path.read_text(encoding="utf-8")


def load_json(path: Path) -> Any:
    return json.loads(path.read_text(encoding="utf-8"))


def write_json(path: Path, value: Any) -> None:
    path.write_text(json.dumps(value, indent=2, sort_keys=True) + "\n", encoding="utf-8")


if __name__ == "__main__":
    raise SystemExit(main())
