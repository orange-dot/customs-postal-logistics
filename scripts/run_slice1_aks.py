#!/usr/bin/env python3
"""Deploy one isolated Slice 1 simulation cell and validate its AKS evidence.

Uses existing registry images by digest. Does not provision Azure resources.
Run outputs, resolved manifests and cluster details stay in ignored artifacts/.
"""

from __future__ import annotations

import argparse
import json
import re
import secrets
import subprocess
import sys
from datetime import UTC, datetime
from pathlib import Path

from run_slice import PROFILE, ROOT, SCENARIO, project_plant_scenario
from slice_evidence import EvidenceError, finalize_bundle


def resource(kind: str, name: str, namespace: str | None, **fields: object) -> dict:
    versions = {"Deployment": "apps/v1"}
    metadata = {"name": name}
    if namespace:
        metadata["namespace"] = namespace
    return {"apiVersion": versions.get(kind, "v1"), "kind": kind, "metadata": metadata, **fields}


def manifests(namespace: str, cell: str, run_id: str, center: str, plant: str) -> list[dict]:
    labels = {"app.kubernetes.io/name": cell, "app.kubernetes.io/part-of": "cpl-slice1"}
    security = {"runAsNonRoot": True, "allowPrivilegeEscalation": False,
                "readOnlyRootFilesystem": True, "capabilities": {"drop": ["ALL"]}}
    mounts = [{"name": "inputs", "mountPath": "/inputs", "readOnly": True},
              {"name": "artifacts", "mountPath": "/artifacts"},
              {"name": "tmp", "mountPath": "/tmp"}]

    def probe(binary: str, port: int, route: str) -> dict:
        return {"exec": {"command": [binary, "healthcheck", "--url", f"http://127.0.0.1:{port}/health/{route}"]},
                "periodSeconds": 5, "timeoutSeconds": 3, "failureThreshold": 3}

    environment = {
        "CPL_ENVIRONMENT": "simulation", "CPL_CENTER_PROFILE": "synthetic-conveyor-v1",
        "CPL_MODBUS_HOST": "127.0.0.1", "CPL_MODBUS_PORT": "1502", "CPL_MODBUS_UNIT_ID": "1",
        "CPL_OPERATION_TIMEOUT_MS": "200", "CPL_LISTEN_URL": "http://127.0.0.1:18081",
        "CPL_COMPONENT_ARTIFACTS": "/artifacts/components/center", "CPL_SIMULATION_RUN_ID": run_id,
        "DOTNET_EnableDiagnostics": "0",
    }
    center_container = {
        "name": "center", "image": center, "imagePullPolicy": "IfNotPresent",
        "env": [{"name": key, "value": value} for key, value in environment.items()] + [
            {"name": "CPL_SIMULATION_CONTROL_TOKEN", "valueFrom": {
                "secretKeyRef": {"name": cell + "-control", "key": "token"}}}],
        "securityContext": security, "volumeMounts": mounts,
        "resources": {"requests": {"cpu": "250m", "memory": "256Mi"},
                      "limits": {"cpu": "1", "memory": "512Mi"}},
        "startupProbe": probe("/app/center/CenterRuntime.Host", 18081, "live") | {"failureThreshold": 30},
        "livenessProbe": probe("/app/center/CenterRuntime.Host", 18081, "live"),
        "readinessProbe": probe("/app/center/CenterRuntime.Host", 18081, "ready"),
    }
    plant_container = {
        "name": "plant", "image": plant, "imagePullPolicy": "IfNotPresent",
        "args": ["--profile", "/inputs/profile.json", "--scenario", "/inputs/plant.json",
                 "--run-id", run_id, "--artifacts", "/artifacts/components/plant",
                 "--modbus-address", "127.0.0.1:1502", "--control-address", "127.0.0.1:18080",
                 "--environment", "simulation", "--lane", "aks-single-line-protocol"],
        "securityContext": security, "volumeMounts": mounts,
        "resources": {"requests": {"cpu": "100m", "memory": "64Mi"},
                      "limits": {"cpu": "1", "memory": "256Mi"}},
        "startupProbe": probe("/plantd", 18080, "live") | {"failureThreshold": 30},
        "livenessProbe": probe("/plantd", 18080, "live"),
        "readinessProbe": probe("/plantd", 18080, "ready"),
    }
    inputs = resource("ConfigMap", cell + "-inputs", namespace, immutable=True, data={
        "profile.json": PROFILE.read_text(), "scenario.json": SCENARIO.read_text(),
        "plant.json": json.dumps(project_plant_scenario()),
    })
    deployment = resource("Deployment", cell, namespace, spec={
        "replicas": 1, "revisionHistoryLimit": 3, "progressDeadlineSeconds": 300,
        "strategy": {"type": "Recreate"}, "selector": {"matchLabels": labels},
        "template": {"metadata": {"labels": labels, "annotations": {"sidecar.istio.io/inject": "false"}},
                     "spec": {
            "automountServiceAccountToken": False, "terminationGracePeriodSeconds": 20,
            "securityContext": {"runAsNonRoot": True, "runAsUser": 1654, "runAsGroup": 1654,
                                "fsGroup": 1654, "seccompProfile": {"type": "RuntimeDefault"}},
            "containers": [plant_container, center_container],
            "volumes": [{"name": "inputs", "configMap": {"name": cell + "-inputs"}},
                        {"name": "artifacts", "emptyDir": {"sizeLimit": "512Mi"}},
                        {"name": "tmp", "emptyDir": {"sizeLimit": "64Mi"}}],
        }},
    })
    return [inputs, deployment]


def main() -> int:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--kubeconfig", type=Path, required=True)
    parser.add_argument("--context", required=True)
    parser.add_argument("--namespace", default="cpl-slice1")
    parser.add_argument("--cell", default="slice1-baseline")
    parser.add_argument("--center-image", required=True)
    parser.add_argument("--plant-image", required=True)
    parser.add_argument("--apply", action="store_true", help="Deploy and execute; otherwise render only")
    args = parser.parse_args()
    for name in (args.namespace, args.cell):
        if not re.fullmatch(r"[a-z][a-z0-9-]{0,44}[a-z0-9]", name):
            parser.error("namespace/cell must be DNS labels, 2–46 characters")
    for image in (args.center_image, args.plant_image):
        if not re.fullmatch(r"[a-zA-Z0-9./:_-]+@sha256:[0-9a-f]{64}", image):
            parser.error("images must be full registry/repository@sha256:<64 hex> references")
    run_id = "slice1-aks-" + datetime.now(UTC).strftime("%Y%m%dT%H%M%SZ")
    bundle = ROOT / "artifacts/simulation" / run_id
    bundle.mkdir(parents=True)
    (bundle / "logs").mkdir()
    items = manifests(args.namespace, args.cell, run_id, args.center_image, args.plant_image)
    manifest_path = bundle / "deployment.json"
    manifest_path.write_text(json.dumps({"apiVersion": "v1", "kind": "List", "items": items}, indent=2) + "\n")
    print(f"run={run_id}\nmanifest={manifest_path}", flush=True)
    if not args.apply:
        return 0

    kubectl = ["kubectl", "--kubeconfig", str(args.kubeconfig), "--context", args.context, "--request-timeout=30s"]

    def kube(*command: str, payload: dict | None = None, timeout: int = 60) -> str:
        result = subprocess.run(kubectl + list(command), input=json.dumps(payload) if payload else None,
                                text=True, capture_output=True, timeout=timeout, check=False)
        if result.returncode:
            # Never include stdin (which can contain the generated control token).
            raise RuntimeError(f"kubectl {' '.join(command)} failed: {result.stderr.strip()}")
        return result.stdout

    pod = None
    try:
        existing = kube("-n", args.namespace, "get", "deployment", args.cell, "--ignore-not-found", "-o", "name")
        if existing.strip():
            raise RuntimeError("cell already exists; use a new --cell to preserve its state and evidence")
        ns = resource("Namespace", args.namespace, None)
        ns["metadata"]["labels"] = {"pod-security.kubernetes.io/enforce": "restricted",
                                      "pod-security.kubernetes.io/enforce-version": "v1.36"}
        if not kube("get", "namespace", args.namespace, "--ignore-not-found", "-o", "name").strip():
            kube("create", "-f", "-", payload=ns)
        kube("apply", "--dry-run=server", "-f", str(manifest_path))
        secret = resource("Secret", args.cell + "-control", args.namespace, type="Opaque",
                          stringData={"token": secrets.token_urlsafe(48)})
        kube("create", "-f", "-", payload=secret)
        kube("apply", "-f", str(manifest_path))
        print("Waiting for the AKS simulation cell...", flush=True)
        print(kube("-n", args.namespace, "rollout", "status", "deployment/" + args.cell,
                   "--timeout=300s", timeout=330), flush=True)
        pods = json.loads(kube("-n", args.namespace, "get", "pods", "-l",
                              "app.kubernetes.io/name=" + args.cell, "-o", "json"))["items"]
        if len(pods) != 1:
            raise RuntimeError("expected exactly one line-owner pod")
        pod = pods[0]["metadata"]["name"]
        (bundle / "pod-before.json").write_text(json.dumps(pods[0], indent=2))
        print("Executing SIM-013 over loopback Modbus TCP inside the AKS pod...", flush=True)
        coordinator = kube("-n", args.namespace, "exec", pod, "-c", "center", "--",
            "/app/coordinator/Slice1Acceptance", "--mode", "docker", "--scenario", "/inputs/scenario.json",
            "--artifacts", "/artifacts", "--run-id", run_id, "--center-url", "http://127.0.0.1:18081",
            "--plant-control-url", "http://127.0.0.1:18080", timeout=60)
        (bundle / "logs/coordinator.log").write_text(coordinator)
        for component in ("plant", "center", "coordinator"):
            target = bundle / "components" / component
            target.mkdir(parents=True)
            content = kube("-n", args.namespace, "exec", pod, "-c", "center", "--", "cat",
                           f"/artifacts/components/{component}/timeline.ndjson")
            (target / "timeline.ndjson").write_text(content)
        after = json.loads(kube("-n", args.namespace, "get", "pod", pod, "-o", "json"))
        (bundle / "pod-after.json").write_text(json.dumps(after, indent=2))
        if any(status["restartCount"] or not status["ready"] for status in after["status"]["containerStatuses"]):
            raise RuntimeError("containers restarted or lost readiness during the scenario")
        finalize_bundle(bundle, SCENARIO, run_id, "aks-single-line-protocol", "wall",
                        {"centerImage": args.center_image, "plantImage": args.plant_image,
                         "kubernetesVersion": json.loads(kube("version", "-o", "json"))["serverVersion"]["gitVersion"]},
                        execution_profile="kubernetes-single-line")
        print(f"SLICE 1 AKS PASS: {bundle}", flush=True)
        return 0
    except (RuntimeError, subprocess.SubprocessError, OSError, ValueError, EvidenceError) as error:
        (bundle / "failure.txt").write_text(str(error) + "\n")
        print(f"SLICE 1 AKS FAIL: {error}\nEvidence: {bundle}", file=sys.stderr)
        return 1
    finally:
        for container in ("plant", "center"):
            try:
                logs = kube("-n", args.namespace, "logs", "deployment/" + args.cell, "-c", container, "--tail=200")
                (bundle / "logs" / f"{container}.log").write_text(logs)
            except (RuntimeError, subprocess.SubprocessError):
                pass


if __name__ == "__main__":
    raise SystemExit(main())
