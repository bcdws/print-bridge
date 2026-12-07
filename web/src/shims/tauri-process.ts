/** 替代 `@tauri-apps/plugin-process`。 */
import { invoke } from './tauri-core';

export async function relaunch(): Promise<void> {
  await invoke<null>('relaunch');
}
