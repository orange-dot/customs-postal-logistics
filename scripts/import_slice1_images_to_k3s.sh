#!/usr/bin/env bash
set -euo pipefail

# Import locally built Slice 1 images into the root-owned containerd used by
# k3s, then recreate the one-shot coordinator Job. Run from the repository
# root, with an interactive terminal so sudo can ask for its password.

readonly namespace="cpl-slice1"
readonly center_image="localhost/cpl-slice1-center:rc1"
readonly simulator_image="localhost/cpl-slice1-simulator:rc1"
readonly repo_root="$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)"
readonly work_dir="$(mktemp -d /tmp/cpl-slice1-images.XXXXXX)"

cleanup() {
    rm -rf -- "$work_dir"
}
trap cleanup EXIT

command -v podman >/dev/null || { echo "podman is required" >&2; exit 1; }
command -v sudo >/dev/null || { echo "sudo is required" >&2; exit 1; }
command -v k3s >/dev/null || { echo "k3s is required" >&2; exit 1; }
command -v kubectl >/dev/null || { echo "kubectl is required" >&2; exit 1; }
command -v jq >/dev/null || { echo "jq is required" >&2; exit 1; }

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
jq 'del(.stepMs) | .clockMode = "wall" | .actions |= map(select(.kind != "submit_movement"))' \
    "$repo_root/scenarios/slice/SIM-013-modbus-reconnect-stale-state.json" \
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

cluster_kubeconfig="${KUBECONFIG:-$HOME/.kube/k3s.yaml}"
export KUBECONFIG="$cluster_kubeconfig"

if ! kubectl -n "$namespace" get secret slice1-control >/dev/null 2>&1; then
    echo "Creating the Slice 1 control token Secret..."
    head -c 32 /dev/urandom | od -An -tx1 | tr -d ' \n' \
        | kubectl -n "$namespace" create secret generic slice1-control --from-file=token=/dev/stdin
fi

echo "Recreating the Slice 1 coordinator Job..."
kubectl -n "$namespace" create configmap slice1-plant-scenario \
    --from-file=SIM-013-modbus-reconnect-stale-state.json="$work_dir/plant-scenario.json" \
    --dry-run=client -o yaml | kubectl apply -f -
kubectl -n "$namespace" apply \
    -f "$repo_root/deploy/k3s/slice1/plant.yaml" \
    -f "$repo_root/deploy/k3s/slice1/center-runtime.yaml"
kubectl -n "$namespace" delete job slice1-coordinator --ignore-not-found
kubectl -n "$namespace" apply -f "$repo_root/deploy/k3s/slice1/coordinator-job.yaml"

echo "Waiting for the application pods to start..."
kubectl -n "$namespace" rollout status deployment/slice1-plant --timeout=90s
kubectl -n "$namespace" rollout status deployment/slice1-center-runtime --timeout=90s

echo "Import and restart complete. Check the scenario with:"
echo "  kubectl -n $namespace get pods,job"
echo "  kubectl -n $namespace logs job/slice1-coordinator"
