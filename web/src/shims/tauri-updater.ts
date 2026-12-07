/**
 * 替代 `@tauri-apps/plugin-updater`：从 GitHub Releases 检查和下载更新（后端 Updates/GitHubUpdater.cs）。
 * `downloadAndInstall` 只把新版本下载、校验、解压到暂存目录；界面随后调用 relaunch，
 * 程序退出后由更新脚本替换文件并重新启动。
 */
import { invoke, listenBridgeEvent } from './tauri-core';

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

interface UpdateCheckResult {
  version: string;
  current_version: string;
  date?: string | null;
  body?: string | null;
}

interface UpdateProgressPayload {
  downloaded: number;
  total: number | null;
}

export async function check(): Promise<Update | null> {
  const result = await invoke<UpdateCheckResult | null>('update_check');
  if (!result) return null;
  return {
    version: result.version,
    currentVersion: result.current_version,
    date: result.date ?? undefined,
    body: result.body ?? undefined,
    async downloadAndInstall(onEvent) {
      let reported = 0;
      let started = false;
      const stop = listenBridgeEvent<UpdateProgressPayload>('update_progress', (progress) => {
        if (!started) {
          started = true;
          onEvent?.({ event: 'Started', data: { contentLength: progress.total ?? undefined } });
        }
        if (progress.downloaded > reported) {
          onEvent?.({ event: 'Progress', data: { chunkLength: progress.downloaded - reported } });
          reported = progress.downloaded;
        }
      });
      try {
        await invoke('update_download', { version: result.version });
        onEvent?.({ event: 'Finished' });
      } finally {
        stop();
      }
    },
  };
}
