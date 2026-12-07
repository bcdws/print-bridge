import type { App } from 'vue';
import { invoke } from '@tauri-apps/api/core';

/**
 * 界面里未处理的错误也写进 TdPrint.log（后端命令 log_frontend_error），方便上传日志后排查。
 * 不在 WebView2 里（浏览器、单测）时 invoke 直接失败，忽略即可。
 */
export function installErrorLogging(app: App): void {
  const report = (source: string, error: unknown) => {
    const detail =
      error instanceof Error
        ? `${error.message}\n${error.stack ?? ''}`
        : typeof error === 'string'
          ? error
          : safeJson(error);
    invoke('log_frontend_error', { source, message: detail.slice(0, 8000) }).catch(() => {});
  };

  app.config.errorHandler = (error, _instance, info) => {
    console.error(error);
    report(`vue:${info}`, error);
  };
  window.addEventListener('error', (event) => report('window', event.error ?? event.message));
  window.addEventListener('unhandledrejection', (event) => report('promise', event.reason));
}

function safeJson(value: unknown): string {
  try {
    return JSON.stringify(value) ?? String(value);
  } catch {
    return String(value);
  }
}
