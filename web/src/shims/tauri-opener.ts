/** 替代 `@tauri-apps/plugin-opener`：只允许打开 http(s) 链接。 */
import { invoke } from './tauri-core';

export async function openUrl(url: string): Promise<void> {
  await invoke<null>('open_url', { url });
}
