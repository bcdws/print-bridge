/** 替代 `@tauri-apps/api/app`。 */
import { invoke } from './tauri-core';

export function getVersion(): Promise<string> {
  return invoke<string>('app_version');
}
