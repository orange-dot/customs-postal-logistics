# CPL Operations Console

Small React/TypeScript operator console for the Center Runtime simulation API.

```bash
npm install
VITE_API_BASE_URL=http://127.0.0.1:18081 npm run dev
```

The default API base is `/api`, intended for a same-origin reverse proxy. Keep
the simulation control token on that proxy or backend; do not put it in the
browser bundle.
