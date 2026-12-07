/**
 * 替代 `@tauri-apps/api/core`：通过 WebView2 消息通道调用 TdPrint.App 的 WebBridge。
 * 请求 `{ id, cmd, args }`，回复 `{ id, ok, data }` 或 `{ id, ok: false, error: { kind, message } }`。
 * 失败时 reject 的是 `{ kind, message }` 普通对象，与旧版 Tauri 命令一致，`errorText` 能直接显示。
 */

export interface CommandError {
  kind: string;
  message: string;
}

interface BridgeReply {
  id: number;
  ok: boolean;
  data?: unknown;
  error?: CommandError;
}

interface WebView2Channel {
  postMessage(message: unknown): void;
  addEventListener(type: 'message', listener: (event: { data: unknown }) => void): void;
}

declare global {
  interface Window {
    chrome?: { webview?: WebView2Channel };
  }
}

const pending = new Map<
  number,
  { resolve: (value: unknown) => void; reject: (reason: unknown) => void }
>();
let nextId = 1;
let listening = false;

function channel(): WebView2Channel | undefined {
  return typeof window === 'undefined' ? undefined : window.chrome?.webview;
}

function listen(webview: WebView2Channel): void {
  if (listening) return;
  listening = true;
  webview.addEventListener('message', (event) => {
    const reply = event.data as BridgeReply | null;
    if (!reply || typeof reply.id !== 'number') return;
    const call = pending.get(reply.id);
    if (!call) return;
    pending.delete(reply.id);
    if (reply.ok) {
      call.resolve(reply.data ?? null);
    } else {
      call.reject(reply.error ?? { kind: 'runtime', message: '未知错误' });
    }
  });
}

export function invoke<T>(cmd: string, args?: Record<string, unknown>): Promise<T> {
  const webview = channel();
  if (!webview) {
    const error: CommandError = {
      kind: 'unsupported',
      message: `界面没有运行在 TdPrint 程序里，无法调用 ${cmd}。请用 TdPrint 打开界面（开发时设置 TDPRINT_DEV_URL）。`,
    };
    return Promise.reject(error);
  }
  listen(webview);
  const id = nextId++;
  return new Promise<T>((resolve, reject) => {
    pending.set(id, { resolve: resolve as (value: unknown) => void, reject });
    webview.postMessage({ id, cmd, args: args ?? {} });
  });
}
