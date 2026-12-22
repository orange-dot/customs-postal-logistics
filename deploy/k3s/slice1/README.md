# Slice 1 on single-node k3s

This profile is for the local single-node k3s cluster. It uses the locally
imported images `localhost/cpl-slice1-center:rc1` and
`localhost/cpl-slice1-simulator:rc1`; both workloads use
`imagePullPolicy: Never`.

k3s writes its kubeconfig to `/etc/rancher/k3s/k3s.yaml`, readable only by root.
Copy it once for your user, and again if k3s regenerates it:

```bash
install -d -m 0700 ~/.kube
sudo install -m 0600 -o "$(id -u)" -g "$(id -g)" \
  /etc/rancher/k3s/k3s.yaml ~/.kube/k3s.yaml
```

The script uses `~/.kube/k3s.yaml` unless `KUBECONFIG` is set.

Build both images, then start a run from the repository root:

```bash
podman build --pull=never --tag localhost/cpl-slice1-center:rc1 \
  --file CenterRuntime.Dockerfile .
podman build --pull=never --tag localhost/cpl-slice1-simulator:rc1 \
  --file simulator/Dockerfile .
scripts/import_slice1_images_to_k3s.sh
```

The script uses `sudo` to import the images and to create the artifact
directories. It also applies the static resources, generates the control-token
Secret if it is missing, and creates the three ConfigMaps the workloads need:
`slice1-contracts`, `slice1-scenario`, and the plant-only
`slice1-plant-scenario`. The token is never stored in this repository.

Do not apply the workload manifests directly. They contain the placeholder run
ID `slice1-k3s`, which the script replaces with `slice1-k3s-<timestamp>`. Each
invocation therefore starts new plant and Center Runtime pods with clean state,
and earlier evidence is kept.

The artifact volume is intentionally a local single-node `hostPath`. Each run
writes to `/var/lib/cpl-slice1/artifacts/<run-id>`. `hostPath` ignores
`fsGroup`, so the script creates the directories with the owners the non-root
pods use. This is a lab profile, not a production storage design.

Validation and rollback:

```bash
export KUBECONFIG=~/.kube/k3s.yaml
kubectl -n cpl-slice1 get pods,job,pvc
kubectl -n cpl-slice1 logs job/slice1-coordinator
kubectl -n cpl-slice1 rollout history deployment/slice1-center-runtime
kubectl -n cpl-slice1 rollout undo deployment/slice1-center-runtime
```
