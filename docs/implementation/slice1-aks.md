# Slice 1 on an existing AKS cluster

`scripts/run_slice1_aks.py` deploys an isolated SIM-013 simulation cell using
existing registry images. It does not provision Azure infrastructure or install
a rollout controller. Python 3.11+, kubectl, and an authenticated kubeconfig
are required. The cluster must already have permission to pull both images.

Build the center and simulator with the repository Dockerfiles, push them to
your registry, and resolve their manifest digests. Supply immutable references:

```bash
python3 scripts/run_slice1_aks.py \
  --kubeconfig "$AKS_KUBECONFIG" --context "$AKS_CONTEXT" \
  --center-image "$CENTER_IMAGE_DIGEST" \
  --plant-image "$PLANT_IMAGE_DIGEST"
```

This renders only. Add `--apply` to deploy and execute the acceptance scenario.
Image variables must contain `registry/repository@sha256:<64 hex>` references.
The default namespace is `cpl-slice1`; the default cell is `slice1-baseline`.
An existing deployment is never replaced: choose a different `--cell` for a
new run. This creates additional workload, so retain only cells you need.

## Isolation and evidence

The Go plant and C# center share one pod, one simulation line, and an ephemeral
artifact volume. Their endpoints bind to loopback; there is no public Service
or ingress. The coordinator executes inside the center container. A generated
control token stays in a Kubernetes Secret, not the rendered manifest.
Containers run without root, with resource limits, read-only root filesystems,
and exec health probes. Istio sidecar injection is explicitly disabled.

The runner projects the plant scenario from the canonical Slice 1 inputs,
executes SIM-013, exports all three component timelines, and validates the
combined evidence bundle. Results are under ignored
`artifacts/simulation/slice1-aks-<timestamp>/`, including image references,
pod snapshots, logs, and the acceptance verdicts. A failure leaves diagnostics
and the workload available for investigation.

This is a single-line protocol baseline, not proof of cross-node networking,
high availability, durable recovery, canary promotion, or automatic rollback.
The coordinator's `docker` mode names the existing HTTP transport path; the
bundle records the actual `kubernetes-single-line` execution profile.

The pod remains running after the test. Export evidence before deleting it:
`emptyDir` contents disappear when the pod is removed. To clean up an explicitly
selected cell, delete its Deployment, `<cell>-inputs` ConfigMap, and
`<cell>-control` Secret using the same explicit kubeconfig, context, and namespace.
Do not delete the entire namespace if it contains other runs.
