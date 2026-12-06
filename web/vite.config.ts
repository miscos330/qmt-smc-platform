import { defineConfig } from 'vite';
import react from '@vitejs/plugin-react';
import tailwindcss from '@tailwindcss/vite';
import path from 'node:path';

export default defineConfig({
  base: './',
  plugins: [react(), tailwindcss()],
  resolve: {
    alias: {
      '@': path.resolve(__dirname, 'src'),
    },
  },
  server: {
    port: 5173,
    proxy: {
      '/api': { target: 'http://127.0.0.1:8899', changeOrigin: true },
      '/hubs': { target: 'http://127.0.0.1:8899', changeOrigin: true, ws: true },
    },
  },
  build: {
    outDir: path.resolve(__dirname, '../server/wwwroot'),
    emptyOutDir: true,
    sourcemap: false,
    chunkSizeWarningLimit: 1400,
    rollupOptions: {
      output: {
        manualChunks: {
          echarts: ['echarts'],
          kline: ['klinecharts'],
          signalr: ['@microsoft/signalr'],
          pinyin: ['pinyin-pro'],
        },
      },
    },
  },
});
