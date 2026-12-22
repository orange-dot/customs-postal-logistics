import { defineConfig, loadEnv } from 'vite';
import react from '@vitejs/plugin-react';

export default defineConfig(({ mode }) => {
  const env = loadEnv(mode, process.cwd(), '');
  const token = env.CPL_SIMULATION_CONTROL_TOKEN;
  return {
    plugins: [react()],
    server: {
      proxy: {
        '/api': {
          target: 'http://127.0.0.1:18081',
          rewrite: (path) => path.replace(/^\/api/, ''),
          configure: (proxy) => {
            proxy.on('proxyReq', (request) => {
              if (token) request.setHeader('authorization', `Bearer ${token}`);
            });
          },
        },
        '/plant': {
          target: 'http://127.0.0.1:18080',
          rewrite: (path) => path.replace(/^\/plant/, ''),
        },
      },
    },
  };
});
