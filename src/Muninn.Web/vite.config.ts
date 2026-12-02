import { defineConfig } from 'vite';

// Served by the host from https://muninn.local/index.html; everything is bundled locally.
export default defineConfig({
  base: './',
  // JSX is handled by Vite's built-in transform; no framework plugin is required.
  esbuild: { jsx: 'automatic' },
  build: {
    outDir: 'dist',
    emptyOutDir: true,
    sourcemap: false,
    // CSP allows only same-origin scripts, so no inline preload helper is injected.
    modulePreload: { polyfill: false },
  },
  server: { host: '127.0.0.1', strictPort: true },
});
