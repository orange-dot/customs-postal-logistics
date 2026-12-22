# Slice 1 on single-node k3s

This profile is for the local single-node k3s cluster. It uses the locally
imported images `localhost/cpl-slice1-center:rc1` and
`localhost/cpl-slice1-simulator:rc1`; both workloads use
`imagePullPolicy: Never`.

Kustomize deliberately does not reach outside its root to read the checked-in
contract and scenario. Apply the namespace and workload resources first, then
create the control-token Secret and the two ConfigMaps. The token is generated
locally and is never stored in this repository. The reliable order is:

```bash
kubectl apply -k deploy/k3s/slice1 --server-side=false
kubectl -n cpl-slice1 create secret generic slice1-control \
  --from-literal=token="$(openssl rand -hex 32)"
kubectl -n cpl-slice1 create configmap slice1-contracts \
  --from-file=synthetic-conveyor-v1.json=contracts/simulation/synthetic-conveyor-v1.json \
  --dry-run=client -o yaml | kubectl apply -f -
kubectl -n cpl-slice1 create configmap slice1-scenario \
  --from-file=SIM-013-modbus-reconnect-stale-state.json=scenarios/slice/SIM-013-modbus-reconnect-stale-state.json \
  --dry-run=client -o yaml | kubectl apply -f -
kubectl -n cpl-slice1 rollout restart deployment/slice1-plant deployment/slice1-center-runtime
kubectl -n cpl-slice1 delete job slice1-coordinator --ignore-not-found
kubectl -n cpl-slice1 apply -f deploy/k3s/slice1/coordinator-job.yaml
```

The artifact volume is intentionally a local single-node `hostPath` under
`/var/lib/cpl-slice1/artifacts`. This is a lab profile, not a production
storage design. The coordinator Job writes its result to the shared volume;
the plant and Center Runtime write their component timelines there as well.

Validation and rollback:

```bash
kubectl -n cpl-slice1 get pods,job,pvc
kubectl -n cpl-slice1 logs job/slice1-coordinator
kubectl -n cpl-slice1 rollout history deployment/slice1-center-runtime
kubectl -n cpl-slice1 rollout undo deployment/slice1-center-runtime
```
