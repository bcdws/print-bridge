/**
 * TdPrint 界面定制：内置白名单、隐藏页开关、诊断日志、错误文案。
 */
import { invoke } from '@/bridge';

/**
 * 网站白名单、IP 白名单页隐藏：业务域名已内置（TDPRINT_BUILTIN_ORIGINS），
 * 局域网 PDA 走固定令牌校验，仓库人员不需要维护白名单。配置文件里已有的白名单仍然生效。
 */
export const TDPRINT_SHOW_WHITELISTS = false;

/**
 * 内置网站白名单：后端始终放行（AccessPolicyRules.BuiltinOrigins，两处同步维护），
 * 界面上隐藏，避免仓库人员误删。
 */
export const TDPRINT_BUILTIN_ORIGINS: readonly string[] = [
  'https://oms.tongdacdsc.com',
  'https://pt.kuasuda.com',
];

/** 内置 IP 白名单（本机回环地址，固定且不可删除），界面上隐藏。 */
export const TDPRINT_BUILTIN_IPS: readonly string[] = ['127.0.0.1'];

/** 网站白名单列表去掉内置项。 */
export function visibleAllowedOrigins(origins: readonly string[]): string[] {
  return origins.filter((origin) => !TDPRINT_BUILTIN_ORIGINS.includes(origin));
}

/** IP 白名单列表去掉内置项。 */
export function visibleAllowedIps(entries: readonly string[]): string[] {
  return entries.filter((entry) => !TDPRINT_BUILTIN_IPS.includes(entry));
}

/** 诊断日志默认文件名：TdPrint-诊断日志-20261125-153000.txt（本机时间）。 */
export function diagnosticsFileName(now: Date = new Date()): string {
  const pad = (value: number) => String(value).padStart(2, '0');
  const date = `${now.getFullYear()}${pad(now.getMonth() + 1)}${pad(now.getDate())}`;
  const time = `${pad(now.getHours())}${pad(now.getMinutes())}${pad(now.getSeconds())}`;
  return `TdPrint-诊断日志-${date}-${time}.txt`;
}

/** 把诊断日志（运行环境、最近任务、应用日志）写到指定文件，返回字节数。 */
export function exportDiagnostics(path: string): Promise<number> {
  return invoke<number>('tdprint_export_diagnostics', { path });
}

export interface UploadedDiagnostics {
  /** 日志仓库里的文件路径，例如 logs/LABEL-01/20261207-153000.txt。 */
  path: string;
  /** 在 GitHub 上查看该文件的地址。 */
  url: string;
}

/** 把诊断日志（与「下载日志」内容相同）上传到私有日志仓库，只在仓库人员点「上传日志」时调用。 */
export function uploadDiagnostics(): Promise<UploadedDiagnostics> {
  return invoke<UploadedDiagnostics>('tdprint_upload_diagnostics');
}

/**
 * 取出可显示的错误信息。命令失败时 reject 的是 `{ kind, message }` 普通对象或字符串，
 * 不是 Error 实例；只判断 `instanceof Error` 会把真实原因吞掉，只剩兜底文案。
 * 有具体原因时显示为「兜底文案：原因」，否则只显示兜底文案。
 */
export function errorText(error: unknown, fallback: string): string {
  const detail = errorDetail(error);
  if (!detail || detail === fallback) return fallback;
  const separator = /[一-鿿]/.test(fallback) ? '：' : ': ';
  return `${fallback}${separator}${detail}`;
}

function errorDetail(error: unknown): string {
  if (typeof error === 'string') return error.trim();
  if (error instanceof Error) return error.message.trim();
  if (error && typeof error === 'object') {
    const message = (error as { message?: unknown }).message;
    if (typeof message === 'string') return message.trim();
    try {
      const json = JSON.stringify(error);
      return json === '{}' ? '' : json;
    } catch {
      return '';
    }
  }
  return '';
}
