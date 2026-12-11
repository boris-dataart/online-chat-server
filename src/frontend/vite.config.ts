import react from '@vitejs/plugin-react';
import { defineConfig } from 'vitest/config';

// The API sets an HttpOnly session cookie and has no CORS, so the browser must see one origin.
// In development Vite proxies /api and /hubs to the Host; in Docker nginx does the same (ADR-0016).
const apiTarget = process.env.CHAT_API_URL ?? 'http://localhost:8080';

export default defineConfig({
  plugins: [react()],
  server: {
    port: 5173,
    strictPort: true,
    proxy: {
      '/api': { target: apiTarget, changeOrigin: false },
      '/hubs': { target: apiTarget, changeOrigin: false, ws: true },
    },
  },
  build: {
    outDir: 'dist',
    // No public source maps in the image (ADR-0016).
    sourcemap: false,
  },
  test: {
    environment: 'jsdom',
    setupFiles: ['./src/test/setup.ts'],
    css: { modules: { classNameStrategy: 'non-scoped' } },
    restoreMocks: true,
  },
});
