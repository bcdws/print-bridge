/**
 * 替代 `@tauri-apps/api/core`：通过 WebView2 消息通道调用 TdPrint.App 的 WebBridge。
 * 请求 `{ id, cmd, args }`，回复 `{ id, ok, data }` 或 `{ id, ok: false, error: { kind, message } }`。
 * 失败时 reject 的是 `{ kind, message }` 普通对象，与旧版 Tauri 命令一致，`errorText` 能直接显示。
 * 后端主动推送的事件是 `{ event, payload }`（如下载更新的进度），用 `listenBridgeEvent` 订阅。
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

interface BridgeEvent {
  event: string;
  payload?: unknown;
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
const eventHandlers = new Map<string, Set<(payload: unknown) => void>>();
let nextId = 1;
let listening = false;

function channel(): WebView2Channel | undefined {
  return typeof window === 'undefined' ? undefined : window.chrome?.webview;
}

function listen(webview: WebView2Channel): void {
  if (listening) return;
  listening = true;
  webview.addEventListener('message', (event) => {
    const pushed = event.data as BridgeEvent | null;
    if (pushed && typeof pushed.event === 'string') {
      eventHandlers.get(pushed.event)?.forEach((handler) => handler(pushed.payload));
      return;
    }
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

/** 订阅后端推送的事件，返回取消订阅函数。不在 WebView2 里时什么都不做。 */
export function listenBridgeEvent<T>(name: string, handler: (payload: T) => void): () => void {
  const webview = channel();
  if (!webview) return () => {};
  listen(webview);
  const handlers = eventHandlers.get(name) ?? new Set();
  eventHandlers.set(name, handlers);
  const wrapped = handler as (payload: unknown) => void;
  handlers.add(wrapped);
  return () => handlers.delete(wrapped);
}
