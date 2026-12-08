/**
 * 「检查更新」：后端按安装方式选更新源（安装版 Velopack，便携版 GitHub Releases）。
 * 下载只把新版本放到暂存目录，界面随后调用 relaunchApp，程序退出后完成替换并重新启动。
 */
import { invoke, listenBridgeEvent } from '@/bridge';

export type UpdateStatus =
  | 'idle'
  | 'checking'
  | 'available'
  | 'not-available'
  | 'downloading'
  | 'installed'
  | 'error';

export interface UpdateInfo {
  version: string;
  currentVersion: string;
  date?: string;
  body?: string;
}

export interface UpdateProgress {
  downloadedBytes: number;
  contentLength: number | null;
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

/** 检查是否有新版本，没有时返回 null。 */
export async function checkForAppUpdate(): Promise<UpdateInfo | null> {
  const result = await invoke<UpdateCheckResult | null>('update_check');
  if (!result) return null;
  return {
    version: result.version,
    currentVersion: result.current_version,
    date: result.date ?? undefined,
    body: result.body ?? undefined,
  };
}

/** 下载并校验指定版本，同时回报字节进度。 */
export async function downloadAppUpdate(
  version: string,
  onProgress: (progress: UpdateProgress) => void,
): Promise<UpdateProgress> {
  let latest: UpdateProgress = { downloadedBytes: 0, contentLength: null };
  const stop = listenBridgeEvent<UpdateProgressPayload>('update_progress', (payload) => {
    latest = { downloadedBytes: payload.downloaded, contentLength: payload.total };
    onProgress(latest);
  });
  try {
    await invoke('update_download', { version });
    return latest;
  } finally {
    stop();
  }
}
