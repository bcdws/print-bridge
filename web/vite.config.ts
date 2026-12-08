/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import tailwindcss from '@tailwindcss/vite';
import { fileURLToPath } from 'node:url';

// 界面由 TdPrint.App 的 WebView2 加载：构建产物输出到 App 的 wwwroot。
export default defineConfig({
  base: './',
  plugins: [vue(), tailwindcss()],
  resolve: {
    alias: {
      '@': fileURLToPath(new URL('./src', import.meta.url)),
    },
  },
  build: {
    outDir: '../src/TdPrint.App/wwwroot',
    emptyOutDir: true,
  },
  clearScreen: false,
  // 开发时 App 通过 TDPRINT_DEV_URL=http://localhost:1420 加载，端口固定。
  server: {
    port: 1420,
    strictPort: true,
  },
  test: {
    // Node 25+ 自带的 localStorage 全局会盖住 jsdom 的实现（未指定存储文件时为 undefined）。
    execArgv: ['--no-experimental-webstorage'],
  },
});
