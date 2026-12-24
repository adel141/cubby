import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import { viteSingleFile } from 'vite-plugin-singlefile';

// npm run dev serves the pages on 5173 and passes /api and /uploads on to the C# server on 4000.
// npm run build:demo makes one HTML file that runs the shop rules from core/ in the browser, with no server.
export default defineConfig(({ mode }) => {
  const demo = mode === 'demo';
  return {
    root: 'client',
    plugins: [react(), demo && viteSingleFile()],
    build: {
      outDir: demo ? '../demo' : 'dist',
      emptyOutDir: true,
      // three.js is one large piece, loaded only when a 3D view needs it.
      chunkSizeWarningLimit: 1200,
    },
    server: {
      port: 5173,
      strictPort: true,
      proxy: {
        '/api': 'http://localhost:4000',
        '/uploads': 'http://localhost:4000',
      },
    },
  };
});
