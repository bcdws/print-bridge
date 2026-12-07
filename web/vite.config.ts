/// <reference types="vitest/config" />
import { defineConfig } from 'vite';
import vue from '@vitejs/plugin-vue';
import tailwindcss from '@tailwindcss/vite';
import { fileURLToPath } from 'node:url';

const shim = (name: string) => fileURLToPath(new URL(`./src/shims/${name}.ts`, import.meta.url));

// 界面由 TdPrint.App 的 WebView2 加载：构建产物输出到 App 的 wwwroot，Tauri 模块换成 WebView2 消息通道的 shim。
export default defineConfig({
  base: './',
  plugins: [vue(), tailwindcss()],
  resolve: {
    alias: {
      '@tauri-apps/api/core': shim('tauri-core'),
      '@tauri-apps/api/app': shim('tauri-app'),
      '@tauri-apps/api/window': shim('tauri-window'),
      '@tauri-apps/plugin-dialog': shim('tauri-dialog'),
      '@tauri-apps/plugin-opener': shim('tauri-opener'),
      '@tauri-apps/plugin-process': shim('tauri-process'),
      '@tauri-apps/plugin-updater': shim('tauri-updater'),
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
    poolOptions: {
      forks: { execArgv: ['--no-experimental-webstorage'] },
    },
  },
});
