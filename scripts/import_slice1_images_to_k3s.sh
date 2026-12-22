#!/usr/bin/env bash
set -euo pipefail

# Import locally built Slice 1 images into the root-owned containerd used by
# k3s, then start a fresh Slice 1 run: new artifact directory, new plant and
# Center Runtime pods, and a new coordinator Job. Use an interactive terminal so
# sudo can ask for its password.

readonly namespace="cpl-slice1"
readonly center_image="localhost/cpl-slice1-center:rc1"
readonly simulator_image="localhost/cpl-slice1-simulator:rc1"
readonly run_id="slice1-k3s-$(date -u +%Y%m%dT%H%M%SZ)"
readonly artifact_root="/var/lib/cpl-slice1/artifacts"
readonly repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
readonly manifests="$repo_root/deploy/k3s/slice1"
readonly work_dir="$(mktemp -d /tmp/cpl-slice1-images.XXXXXX)"

cleanup() {
    rm -rf -- "$work_dir"
}
trap cleanup EXIT

# The manifests carry the placeholder run ID "slice1-k3s". Replacing it changes
# the pod templates, so every run gets new pods even though the image tags stay
# the same.
apply_for_run() {
    sed "s/slice1-k3s/$run_id/g" "$manifests/$1" | kubectl -n "$namespace" apply -f -
}

apply_config_map() {
    kubectl -n "$namespace" create configmap "$1" --from-file="$2" \
        --dry-run=client -o yaml | kubectl -n "$namespace" apply -f -
}

command -v podman >/dev/null || { echo "podman is required" >&2; exit 1; }
command -v sudo >/dev/null || { echo "sudo is required" >&2; exit 1; }
command -v k3s >/dev/null || { echo "k3s is required" >&2; exit 1; }
command -v kubectl >/dev/null || { echo "kubectl is required" >&2; exit 1; }
command -v python3 >/dev/null || { echo "python3 is required" >&2; exit 1; }

# k3s writes its kubeconfig for root only, so kubectl needs a user-owned copy.
if [[ -z "${KUBECONFIG:-}" ]]; then
    export KUBECONFIG="$HOME/.kube/k3s.yaml"
    [[ -r "$KUBECONFIG" ]] || {
        echo "Missing or unreadable kubeconfig: $KUBECONFIG" >&2
        echo "Set KUBECONFIG, or copy the one k3s generated:" >&2
        echo "  install -d -m 0700 ~/.kube" >&2
        echo "  sudo install -m 0600 -o \"\$(id -u)\" -g \"\$(id -g)\" /etc/rancher/k3s/k3s.yaml ~/.kube/k3s.yaml" >&2
        exit 1
    }
fi

podman image exists "$center_image" || {
    echo "Missing local image: $center_image" >&2
    echo "Build it first with: podman build --pull=never --tag $center_image --file CenterRuntime.Dockerfile ." >&2
    exit 1
}
podman image exists "$simulator_image" || {
    echo "Missing local image: $simulator_image" >&2
    echo "Build it first with: podman build --pull=never --tag $simulator_image --file simulator/Dockerfile ." >&2
    exit 1
}

echo "Exporting $center_image..."
podman save --format oci-archive --output "$work_dir/center.tar" "$center_image"
echo "Exporting $simulator_image..."
podman save --format oci-archive --output "$work_dir/simulator.tar" "$simulator_image"

echo "Preparing the plant-only wall-clock scenario..."
# Same projection as the Podman and AKS lanes; plantd rejects SIM scenario IDs.
PYTHONPATH="$repo_root/scripts" python3 -c \
    'import json, run_slice; print(json.dumps(run_slice.project_plant_scenario(), indent=2))' \
    > "$work_dir/plant-scenario.json"

echo "Importing images into k3s containerd (sudo may ask for your password)..."
sudo k3s ctr -n k8s.io images import \
    "$work_dir/center.tar"
sudo k3s ctr -n k8s.io images import \
    "$work_dir/simulator.tar"

echo "Images now present in k3s:"
sudo k3s ctr -n k8s.io images list | grep -E 'cpl-slice1-(center|simulator)' || {
    echo "k3s image import completed but the expected image names were not found" >&2
    exit 1
}

echo "Applying the namespace, artifact volume, and baseline Service..."
kubectl apply -k "$manifests"

if ! kubectl -n "$namespace" get secret slice1-control >/dev/null 2>&1; then
    echo "Creating the Slice 1 control token Secret..."
    head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n' \
        | kubectl -n "$namespace" create secret generic slice1-control --from-file=token=/dev/stdin
fi

scenario="SIM-013-modbus-reconnect-stale-state.json"
apply_config_map slice1-contracts \
    "synthetic-conveyor-v1.json=$repo_root/contracts/simulation/synthetic-conveyor-v1.json"
apply_config_map slice1-scenario "$scenario=$repo_root/scenarios/slice/$scenario"
apply_config_map slice1-plant-scenario "$scenario=$work_dir/plant-scenario.json"

# hostPath ignores fsGroup, so the non-root pods need directories they own:
# UID 65532 for the plant, UID 1654 for Center Runtime and the coordinator.
echo "Creating $artifact_root/$run_id (sudo may ask for your password)..."
sudo install -d -m 0755 "$artifact_root"
sudo install -d -m 0755 -o 1654 -g 1654 \
    "$artifact_root/$run_id" \
    "$artifact_root/$run_id/components" \
    "$artifact_root/$run_id/components/center" \
    "$artifact_root/$run_id/components/coordinator"
sudo install -d -m 0755 -o 65532 -g 65532 "$artifact_root/$run_id/components/plant"

echo "Starting run $run_id..."
kubectl -n "$namespace" delete job slice1-coordinator --ignore-not-found
apply_for_run plant.yaml
kubectl -n "$namespace" rollout status deployment/slice1-plant --timeout=90s
apply_for_run center-runtime.yaml
kubectl -n "$namespace" rollout status deployment/slice1-center-runtime --timeout=90s
apply_for_run coordinator-job.yaml

echo "Run $run_id started. Evidence: $artifact_root/$run_id"
echo "Check the scenario with:"
echo "  export KUBECONFIG=$KUBECONFIG"
echo "  kubectl -n $namespace get pods,job"
echo "  kubectl -n $namespace logs job/slice1-coordinator"
