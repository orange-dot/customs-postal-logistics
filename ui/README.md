# CPL Operations Console

Small React/TypeScript operator console for the Center Runtime simulation API.

The browser calls only same-origin paths. A proxy forwards `/api` to Center
Runtime and adds the simulation control token, and forwards `/plant` to the
plant control API. The token stays on the proxy and never enters the browser
bundle.

Anyone who can reach the proxy can control the simulation, so keep it on
loopback.

The console can advance simulation time, but it cannot pause it or change its
speed: the plant control API has no such commands yet.

## Development

With Center Runtime on `127.0.0.1:18081` and the plant on `127.0.0.1:18080`,
start Vite with the token Center Runtime was started with:

```bash
npm ci
CPL_SIMULATION_CONTROL_TOKEN="$TOKEN" npm run dev
```

## Container

```bash
npm ci && npm run build
podman build --tag localhost/cpl-operations-console .
CPL_SIMULATION_CONTROL_TOKEN="$TOKEN" podman run --rm \
  --publish 127.0.0.1:8080:8080 \
  --env CPL_SIMULATION_CONTROL_TOKEN \
  --env CPL_CENTER_URL=http://host.containers.internal:18081 \
  --env CPL_PLANT_URL=http://host.containers.internal:18080 \
  localhost/cpl-operations-console
```

Nginx does not start if the token is missing.
