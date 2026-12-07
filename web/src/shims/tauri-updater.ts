/**
 * 替代 `@tauri-apps/plugin-updater`。自动更新改用 Velopack 后再实现（docs/handoff.md 第 6 步），
 * 在那之前 `check()` 始终返回 null，界面显示"已是最新版本"。
 */

export type DownloadEvent =
  | { event: 'Started'; data: { contentLength?: number } }
  | { event: 'Progress'; data: { chunkLength: number } }
  | { event: 'Finished' };

export interface Update {
  version: string;
  currentVersion: string;
  date?: string;
  body?: string;
  downloadAndInstall(onEvent?: (event: DownloadEvent) => void): Promise<void>;
}

export async function check(): Promise<Update | null> {
  return null;
}
