import { invoke } from '@/bridge';
import type {
  AgentConfig,
  DoctorReport,
  PaperInfo,
  PrinterInfo,
  TaskHistoryEvent,
  TaskHistoryJob,
} from '@/types';

/** 读取已保存的配置。 */
export function getConfig(): Promise<AgentConfig> {
  return invoke<AgentConfig>('get_config');
}

/** 状态检测。 */
export function runDoctor(): Promise<DoctorReport> {
  return invoke<DoctorReport>('run_doctor');
}

/** 保存配置，返回后端规范化后的配置。 */
export function saveConfig(config: AgentConfig): Promise<AgentConfig> {
  return invoke<AgentConfig>('save_config', { config });
}

/** 程序版本号。 */
export function getAppVersion(): Promise<string> {
  return invoke<string>('app_version');
}

/** 是否为 Debug 构建（开发时改端口不自动重启）。 */
export function isDebugBuild(): Promise<boolean> {
  return invoke<boolean>('is_debug_build');
}

/** 重启程序。 */
export async function relaunchApp(): Promise<void> {
  await invoke<null>('relaunch');
}

/** 弹出系统「另存为」对话框，取消时返回 null。 */
export function saveFileDialog(options: {
  defaultPath?: string;
  filters?: { name: string; extensions: string[] }[];
}): Promise<string | null> {
  return invoke<string | null>('dialog_save', { options });
}

/** 读取最近任务历史。 */
export function getTaskHistory(): Promise<TaskHistoryJob[]> {
  return invoke<TaskHistoryJob[]>('get_task_history');
}

/** 读取指定任务的历史事件。 */
export function getTaskHistoryEvents(jobId: string): Promise<TaskHistoryEvent[]> {
  return invoke<TaskHistoryEvent[]>('get_task_history_events', { jobId });
}

/** 清空本地任务历史。 */
export function clearTaskHistory(): Promise<void> {
  return invoke<void>('clear_task_history');
}

/** 读取打印机列表。 */
export function fetchPrinters(): Promise<PrinterInfo[]> {
  return invoke<PrinterInfo[]>('list_printers');
}

/** 读取指定打印机驱动报告的纸张。 */
export function fetchPapers(printerName: string): Promise<PaperInfo[]> {
  return invoke<PaperInfo[]>('list_papers', { printerName });
}

/** 用当前默认打印设置打一张校准页。 */
export function printTestPage(config: AgentConfig): Promise<void> {
  return invoke<void>('print_test', { config });
}
