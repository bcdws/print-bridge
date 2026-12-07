/** 替代 `@tauri-apps/plugin-dialog`：由 TdPrint.App 弹出系统文件对话框，取消时返回 null。 */
import { invoke } from './tauri-core';

export interface DialogFilter {
  name: string;
  extensions: string[];
}

export interface OpenDialogOptions {
  multiple?: boolean;
  defaultPath?: string;
  filters?: DialogFilter[];
}

export interface SaveDialogOptions {
  defaultPath?: string;
  filters?: DialogFilter[];
}

export function open(options: OpenDialogOptions = {}): Promise<string | null> {
  return invoke<string | null>('dialog_open', { options });
}

export function save(options: SaveDialogOptions = {}): Promise<string | null> {
  return invoke<string | null>('dialog_save', { options });
}
