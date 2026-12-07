<script setup lang="ts">
import { computed, onBeforeUnmount, onMounted, ref, shallowRef, watch } from 'vue';
import { useI18n } from 'vue-i18n';
import {
  Download,
  ExternalLink,
  FileDown,
  FileUp,
  Globe,
  Info,
  ListChecks,
  Monitor,
  Network,
  Moon,
  Printer,
  RefreshCw,
  RotateCw,
  Save,
  Shuffle,
  SlidersHorizontal,
  Sun,
  Trash2,
  Upload,
  Unplug,
  X,
} from '@lucide/vue';
import type { Component } from 'vue';
import { getVersion } from '@tauri-apps/api/app';
import { open as openDialog, save as saveDialog } from '@tauri-apps/plugin-dialog';
import { openUrl } from '@tauri-apps/plugin-opener';
import appIcon from '@/assets/app-icon.png';
import {
  exportConfigFile,
  fetchPapers,
  fetchPrinters,
  clearTaskHistory,
  getConfig,
  getCliIntegrationStatus,
  getTaskHistory,
  getTaskHistoryEvents,
  importConfigFile,
  isDebugBuild,
  installCliIntegration,
  printTestPage,
  previewConfigImport,
  saveConfig,
  testRemoteConnection,
  uninstallCliIntegration,
} from '@/api';
import type {
  AgentConfig,
  CliIntegrationStatus,
  EffectivePaper,
  ExportConfigOptions,
  ImportPreview,
  PaperInfo,
  PrinterInfo,
  TaskHistoryEvent,
  TaskHistoryJob,
  TaskHistorySource,
  TaskHistoryStatus,
} from '@/types';
import {
  checkForAppUpdate,
  downloadAndInstallAppUpdate,
  relaunchApp,
  toUpdateInfo,
  type UpdateInfo,
  type UpdateProgress,
  type UpdateStatus,
} from '@/updater';
import type { Update } from '@tauri-apps/plugin-updater';
import { Alert, AlertDescription } from '@/components/ui/alert';
import { Badge } from '@/components/ui/badge';
import { Button } from '@/components/ui/button';
import { Card, CardContent, CardHeader, CardTitle } from '@/components/ui/card';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { ScrollArea } from '@/components/ui/scroll-area';
import {
  Select,
  SelectContent,
  SelectItem,
  SelectTrigger,
  SelectValue,
} from '@/components/ui/select';
import { Switch } from '@/components/ui/switch';
import {
  Table,
  TableBody,
  TableCell,
  TableEmpty,
  TableHead,
  TableHeader,
  TableRow,
} from '@/components/ui/table';
import CliIntegrationRow from '@/components/CliIntegrationRow.vue';
import SettingRow from '@/components/SettingRow.vue';
import SettingSection from '@/components/SettingSection.vue';
import StatusDoctorSheet from '@/components/StatusDoctorSheet.vue';
import { DEFAULT_UI_LANGUAGE, isUiLanguage, setI18nLocale, type UiLanguage } from '@/i18n';
import { fitWindowToContent, stackedHeight } from '@/window-fit';
import {
  TDPRINT_SHOW_CLI,
  TDPRINT_SHOW_CONFIG_TRANSFER,
  TDPRINT_SHOW_REMOTE,
  TDPRINT_SHOW_WHITELISTS,
  TDPRINT_SHOW_REPOSITORY_LINKS,
  diagnosticsFileName,
  uploadDiagnostics,
  errorText,
  exportDiagnostics,
  visibleAllowedIps,
  visibleAllowedOrigins,
} from '@/tdprint';

const DEFAULT_PAPER: EffectivePaper = {
  width_mm: 60,
  height_mm: 40,
};
const DEFAULT_REMOTE_CONFIG: AgentConfig['remote'] = {
  enabled: false,
  endpoint_url: null,
  bearer_token: null,
  device_id: null,
  device_name: null,
  poll_interval_seconds: 10,
  max_report_retries: 10,
  history_retention_days: 3,
};

const GITHUB_REPOSITORY_URL = 'https://github.com/bcdws/print-bridge';
const GITHUB_RELEASES_URL = 'https://github.com/bcdws/print-bridge/releases';
/** 上游项目主页，用于保留 Apache-2.0 归属声明。 */
const UPSTREAM_REPOSITORY_URL = 'https://github.com/vergil-lai/print-bridge';
const MIN_SERVICE_PORT = 10000;
const MAX_SERVICE_PORT = 65535;
const MIN_REMOTE_POLL_INTERVAL_SECONDS = 3;
const MIN_REMOTE_MAX_REPORT_RETRIES = 1;
const REQUIRED_LOOPBACK_IP = '127.0.0.1';
const THEME_STORAGE_KEY = 'printbridge.theme';
type ThemeMode = 'system' | 'light' | 'dark';

const DEFAULT_APP_CONFIG: AgentConfig['app'] = {
  autostart: false,
  language: DEFAULT_UI_LANGUAGE,
};

const config = ref<AgentConfig | null>(null);
const activeTab = ref('settings');
const doctorOpen = ref(false);
const doctorNeedsAttention = ref(false);
const printers = ref<PrinterInfo[]>([]);
const papers = ref<PaperInfo[]>([]);
const taskHistory = ref<TaskHistoryJob[]>([]);
const selectedTaskJobId = ref<string | null>(null);
const selectedTaskEvents = ref<TaskHistoryEvent[]>([]);
const themeMode = ref<ThemeMode>(readThemeMode());
const originDraft = ref('');
const originErrorMessage = ref('');
const ipDraft = ref('');
const ipErrorMessage = ref('');
const errorMessage = ref('');
const successMessage = ref('');
const loadingConfig = ref(true);
const loadingPrinters = ref(false);
const loadingPapers = ref(false);
const loadingTaskHistory = ref(false);
const loadingTaskEvents = ref(false);
const clearingTaskHistory = ref(false);
const confirmingClearTaskHistory = ref(false);
const saving = ref(false);
const savingWhitelist = ref(false);
const exportingConfig = ref(false);
const importingConfig = ref(false);
const previewingConfigImport = ref(false);
const showExportDialog = ref(false);
const showImportDialog = ref(false);
const showEmptyPasswordTokenConfirm = ref(false);
const exportPassword = ref('');
const importPassword = ref('');
const importPath = ref('');
const importPreview = ref<ImportPreview | null>(null);
const importErrorMessage = ref('');
const exportOptions = ref<ExportConfigOptions>(defaultExportOptions());
const testingPrint = ref(false);
const testingRemote = ref(false);
const cliIntegrationStatus = ref<CliIntegrationStatus | null>(null);
const changingCliIntegration = ref(false);
const activePort = ref<number | null>(null);
const appVersion = ref('-');
const updateStatus = ref<UpdateStatus>('idle');
const updateMessage = ref('');
const availableUpdate = shallowRef<Update | null>(null);
const updateInfo = ref<UpdateInfo | null>(null);
const updateProgress = ref<UpdateProgress>({
  downloadedBytes: 0,
  contentLength: null,
});
let colorSchemeQuery: MediaQueryList | null = null;
let taskHistoryRequestId = 0;
let taskEventsRequestId = 0;

const { t } = useI18n();

/** UI 请求当前使用的本地服务端口。 */
const servicePort = computed(() => activePort.value ?? config.value?.service.port ?? 0);
/** 保存的配置端口是否还未在当前服务中生效。 */
const hasPendingPortChange = computed(
  () =>
    activePort.value !== null &&
    config.value !== null &&
    config.value.service.port !== activePort.value,
);
/** 顶部状态栏显示的可读状态。 */
const statusLabel = computed(() => {
  if (loadingConfig.value) return t('loading');
  if (errorMessage.value || doctorNeedsAttention.value) return t('needsAttention');
  return t('ready');
});
/** 侧栏状态卡片：加载中 / 正常 / 需处理。 */
const serviceState = computed<'loading' | 'ready' | 'attention'>(() => {
  if (loadingConfig.value) return 'loading';
  if (errorMessage.value || doctorNeedsAttention.value) return 'attention';
  return 'ready';
});
const serviceDotClass = computed(
  () =>
    ({
      loading: 'bg-amber-500',
      ready: 'bg-emerald-500',
      attention: 'bg-destructive',
    })[serviceState.value],
);

interface NavItem {
  value: string;
  label: string;
  icon: Component;
  description: string;
}

/** 侧栏导航；隐藏页由 TDPRINT_SHOW_* 开关控制。 */
const navItems = computed<NavItem[]>(() => [
  {
    value: 'settings',
    label: t('navSettings'),
    icon: SlidersHorizontal,
    description: t('pageSettingsDescription'),
  },
  ...(TDPRINT_SHOW_REMOTE
    ? [{ value: 'remote', label: t('remote'), icon: Unplug, description: '' }]
    : []),
  ...(TDPRINT_SHOW_WHITELISTS
    ? [
        { value: 'website-whitelist', label: t('websiteWhitelist'), icon: Globe, description: '' },
        { value: 'ip-whitelist', label: t('ipWhitelist'), icon: Network, description: '' },
      ]
    : []),
  { value: 'logs', label: t('navTasks'), icon: ListChecks, description: t('pageTasksDescription') },
  { value: 'updates', label: t('about'), icon: Info, description: t('pageAboutDescription') },
]);
const activeNavItem = computed(
  () => navItems.value.find((item) => item.value === activeTab.value) ?? navItems.value[0],
);
const pageTitle = computed(() => activeNavItem.value.label);
const pageDescription = computed(() => activeNavItem.value.description);
/** 仅在需要显式提交的设置页显示保存按钮。 */
const showsSaveButton = computed(
  () => activeTab.value === 'settings' || activeTab.value === 'remote',
);
/** 更新器当前是否正在检查新版本。 */
const checkingUpdate = computed(() => updateStatus.value === 'checking');
/** 当前是否正在下载或安装更新。 */
const installingUpdate = computed(() => updateStatus.value === 'downloading');
/** 更新安装下载进度百分比。 */
const updateProgressPercent = computed(() => {
  const contentLength = updateProgress.value.contentLength;
  if (!contentLength) return 0;

  return Math.min(100, Math.round((updateProgress.value.downloadedBytes / contentLength) * 100));
});
/** 更新安装时显示的下载进度文本。 */
const updateProgressText = computed(() => {
  const { downloadedBytes, contentLength } = updateProgress.value;
  if (!contentLength) return formatBytes(downloadedBytes);

  return `${formatBytes(downloadedBytes)} / ${formatBytes(contentLength)}`;
});
/** 更新面板中显示的当前版本。 */
const currentAppVersion = computed(() => updateInfo.value?.currentVersion ?? appVersion.value);
/** 更新面板中显示的可用版本。 */
const availableUpdateVersion = computed(() => updateInfo.value?.version ?? '-');
/** 根据当前更新状态生成主按钮文案。 */
const updateButtonLabel = computed(() => {
  if (installingUpdate.value) return t('updating');
  if (updateInfo.value?.version) return `${t('updateToVersion')} v${updateInfo.value.version}`;

  return t('downloadAndInstall');
});
/** 当前配置是否足够提交测试打印。 */
const canTestPrint = computed(
  () =>
    Boolean(config.value?.printing.default_printer) &&
    Boolean(config.value?.printing.default_paper),
);
/** 默认打印机选择项的双向计算值。 */
const selectedPrinter = computed({
  get: () => config.value?.printing.default_printer ?? '',
  set: (value: string) => {
    if (!config.value) return;
    config.value.printing.default_printer = value || null;
  },
});

/** 纸张预设或自定义纸张选择项的双向计算值。 */
const selectedPaper = computed({
  get: () => {
    const currentPaper = config.value?.printing.default_paper;
    if (!currentPaper) return 'custom';

    return matchingPaper(currentPaper)?.id ?? 'custom';
  },
  set: (paperId: string) => {
    const paper = papers.value.find((item) => item.id === paperId);
    if (!paper || !config.value) return;

    config.value.printing.default_paper = {
      width_mm: paper.width_mm,
      height_mm: paper.height_mm,
    };
  },
});
/** 当前选中的任务摘要。 */
const selectedTask = computed(
  () => taskHistory.value.find((item) => item.job_id === selectedTaskJobId.value) ?? null,
);

/** 当前设置的 UI 语言。 */
const currentLanguage = computed(() => config.value?.app.language ?? DEFAULT_APP_CONFIG.language);

watch(currentLanguage, (language) => setI18nLocale(language), { immediate: true });

/** 确保加载后的配置始终有可用的默认纸张对象。 */
function normalizeConfig(value: AgentConfig): AgentConfig {
  return {
    ...value,
    app: {
      ...DEFAULT_APP_CONFIG,
      ...value.app,
      language: isUiLanguage(value.app?.language)
        ? value.app.language
        : DEFAULT_APP_CONFIG.language,
    },
    security: {
      ...value.security,
      allowed_ips: normalizeAllowedIps(value.security.allowed_ips ?? []),
    },
    printing: {
      ...value.printing,
      default_paper: value.printing.default_paper ?? { ...DEFAULT_PAPER },
    },
    remote: {
      ...DEFAULT_REMOTE_CONFIG,
      ...value.remote,
    },
  };
}

function defaultExportOptions(): ExportConfigOptions {
  return {
    service_port: true,
    allowed_origins: true,
    allowed_ips: true,
    remote_enabled: true,
    remote_endpoint_url: true,
    remote_bearer_token: true,
    remote_poll_interval_seconds: true,
    remote_max_report_retries: true,
  };
}

/** 判断已存储的字符串是否是支持的主题模式。 */
function isThemeMode(value: string | null): value is ThemeMode {
  return value === 'system' || value === 'light' || value === 'dark';
}

/** 从本地存储读取已保存的主题模式。 */
function readThemeMode(): ThemeMode {
  if (typeof window === 'undefined') return 'system';

  const storedMode = window.localStorage.getItem(THEME_STORAGE_KEY);
  return isThemeMode(storedMode) ? storedMode : 'system';
}

/** 把选择的主题或系统推导出的主题应用到页面。 */
function applyTheme(mode: ThemeMode): void {
  if (typeof window === 'undefined') return;

  const prefersDark = window.matchMedia('(prefers-color-scheme: dark)').matches;
  const shouldUseDark = mode === 'dark' || (mode === 'system' && prefersDark);

  document.documentElement.classList.toggle('dark', shouldUseDark);
  document.documentElement.style.colorScheme = shouldUseDark ? 'dark' : 'light';
}

/** 保存选择的主题模式，并立即应用。 */
function setThemeMode(value: string): void {
  const nextMode = isThemeMode(value) ? value : 'system';

  themeMode.value = nextMode;
  window.localStorage.setItem(THEME_STORAGE_KEY, nextMode);
  applyTheme(nextMode);
}

/** 更新 UI 语言，随保存配置持久化。 */
function setLanguage(value: string): void {
  if (!config.value) return;
  config.value.app.language = isUiLanguage(value) ? value : DEFAULT_APP_CONFIG.language;
}

/** 生成单个主题选项按钮的样式类。 */
function segmentedOptionClass(isActive: boolean): string {
  return [
    'inline-flex h-8 items-center justify-center gap-1.5 rounded-md px-2 text-sm font-medium whitespace-nowrap transition-colors',
    'focus-visible:outline-none focus-visible:ring-2 focus-visible:ring-ring focus-visible:ring-offset-2 focus-visible:ring-offset-background',
    isActive
      ? 'bg-card text-foreground shadow-sm ring-1 ring-border'
      : 'text-muted-foreground hover:text-foreground',
  ].join(' ');
}

function themeOptionClass(mode: ThemeMode): string {
  return segmentedOptionClass(themeMode.value === mode);
}

function languageOptionClass(language: UiLanguage): string {
  return segmentedOptionClass(currentLanguage.value === language);
}

/** 系统配色变化时重新应用系统主题。 */
function handleSystemThemeChange(): void {
  if (themeMode.value === 'system') {
    applyTheme('system');
  }
}

/** 注册系统主题模式需要的系统配色监听器。 */
function setupThemeSync(): void {
  if (typeof window === 'undefined') return;

  colorSchemeQuery = window.matchMedia('(prefers-color-scheme: dark)');
  colorSchemeQuery.addEventListener('change', handleSystemThemeChange);
}

/** 返回可编辑的纸张配置，必要时创建默认纸张。 */
function currentPaper(): EffectivePaper {
  if (!config.value) return DEFAULT_PAPER;
  if (!config.value.printing.default_paper) {
    config.value.printing.default_paper = { ...DEFAULT_PAPER };
  }

  return config.value.printing.default_paper;
}

/** 查找与给定纸张尺寸相同的打印机纸张预设。 */
function matchingPaper(paper: EffectivePaper): PaperInfo | undefined {
  return papers.value.find(
    (item) =>
      Math.abs(item.width_mm - paper.width_mm) < 0.01 &&
      Math.abs(item.height_mm - paper.height_mm) < 0.01,
  );
}

/** 输入值有效时更新配置中的服务端口。 */
function setPort(value: string | number): void {
  if (!config.value) return;
  const port = Number(value);
  if (Number.isInteger(port)) {
    config.value.service.port = Math.min(MAX_SERVICE_PORT, Math.max(MIN_SERVICE_PORT, port));
  }
}

/** 输入值有效时更新一个自定义纸张尺寸。 */
function setPaperDimension(key: keyof EffectivePaper, value: string | number): void {
  const dimension = Number(value);
  if (Number.isFinite(dimension) && dimension > 0) {
    currentPaper()[key] = dimension;
  }
}

/** 更新远程任务配置中的可空字符串。 */
function setRemoteString(
  key: 'endpoint_url' | 'bearer_token' | 'device_id' | 'device_name',
  value: string | number,
): void {
  if (!config.value) return;
  const nextValue = String(value).trim();
  config.value.remote[key] = nextValue || null;
}

/** 更新远程任务配置中的正整数。 */
function setRemoteNumber(
  key: 'poll_interval_seconds' | 'max_report_retries',
  value: string | number,
): void {
  if (!config.value) return;
  const nextValue = Number(value);
  if (Number.isInteger(nextValue)) {
    const minValue =
      key === 'poll_interval_seconds'
        ? MIN_REMOTE_POLL_INTERVAL_SECONDS
        : MIN_REMOTE_MAX_REPORT_RETRIES;
    config.value.remote[key] = Math.max(minValue, nextValue);
  }
}

/** 关闭顶部提示消息。 */
function dismissMessage(kind: 'error' | 'success'): void {
  if (kind === 'error') {
    errorMessage.value = '';
  } else {
    successMessage.value = '';
  }
}

function openExportDialog(): void {
  exportOptions.value = defaultExportOptions();
  exportPassword.value = '';
  showEmptyPasswordTokenConfirm.value = false;
  showExportDialog.value = true;
}

async function handleExportConfig(): Promise<void> {
  if (exportOptions.value.remote_bearer_token && exportPassword.value.length === 0) {
    showEmptyPasswordTokenConfirm.value = true;
    return;
  }

  await runExportConfig();
}

async function confirmEmptyPasswordExport(): Promise<void> {
  showEmptyPasswordTokenConfirm.value = false;
  await runExportConfig();
}

const exportingDiagnostics = ref(false);

/** TdPrint：导出诊断日志（运行环境、最近任务、应用日志），供仓库人员发给开发分析。 */
async function downloadDiagnostics(): Promise<void> {
  exportingDiagnostics.value = true;
  errorMessage.value = '';
  successMessage.value = '';

  try {
    const path = await saveDialog({
      defaultPath: diagnosticsFileName(),
      filters: [{ name: 'TdPrint Log', extensions: ['txt'] }],
    });
    if (!path) return;

    await exportDiagnostics(path);
    successMessage.value = t('logsDownloaded');
  } catch (error) {
    errorMessage.value = errorText(error, t('downloadLogsFailed'));
  } finally {
    exportingDiagnostics.value = false;
  }
}

const uploadingDiagnostics = ref(false);

/** TdPrint：把诊断日志上传到日志仓库，只在点按钮时上传。 */
async function handleUploadDiagnostics(): Promise<void> {
  uploadingDiagnostics.value = true;
  errorMessage.value = '';
  successMessage.value = '';

  try {
    const uploaded = await uploadDiagnostics();
    successMessage.value = `${t('logsUploaded')}${uploaded.path}`;
  } catch (error) {
    errorMessage.value = errorText(error, t('uploadLogsFailed'));
  } finally {
    uploadingDiagnostics.value = false;
  }
}

async function runExportConfig(): Promise<void> {
  exportingConfig.value = true;
  errorMessage.value = '';
  successMessage.value = '';

  try {
    const path = await saveDialog({
      defaultPath: 'printbridge-config.json',
      filters: [{ name: 'TdPrint Config', extensions: ['json'] }],
    });
    if (!path) return;

    await exportConfigFile(path, exportPassword.value, exportOptions.value);
    showExportDialog.value = false;
    successMessage.value = t('configExported');
  } catch (error) {
    errorMessage.value = errorText(error, t('exportConfigFailed'));
  } finally {
    exportingConfig.value = false;
  }
}

function openImportDialog(): void {
  importPassword.value = '';
  importPath.value = '';
  importPreview.value = null;
  importErrorMessage.value = '';
  showImportDialog.value = true;
}

function resetImportPreview(): void {
  importPreview.value = null;
  importErrorMessage.value = '';
}

async function chooseImportFile(): Promise<void> {
  const path = await openDialog({
    multiple: false,
    filters: [{ name: 'TdPrint Config', extensions: ['json'] }],
  });
  if (typeof path === 'string') {
    importPath.value = path;
    resetImportPreview();
  }
}

async function handlePreviewConfigImport(): Promise<void> {
  if (!importPath.value) return;
  previewingConfigImport.value = true;
  importErrorMessage.value = '';
  errorMessage.value = '';
  successMessage.value = '';

  try {
    importPreview.value = await previewConfigImport(importPath.value, importPassword.value);
  } catch (error) {
    importPreview.value = null;
    importErrorMessage.value = errorText(error, t('importPreviewFailed'));
  } finally {
    previewingConfigImport.value = false;
  }
}

async function handleImportConfig(): Promise<void> {
  if (!importPath.value || !importPreview.value) return;
  importingConfig.value = true;
  importErrorMessage.value = '';
  errorMessage.value = '';
  successMessage.value = '';

  try {
    config.value = normalizeConfig(
      await importConfigFile(importPath.value, importPassword.value, importPreview.value.file_hash),
    );
    showImportDialog.value = false;
    successMessage.value = t('configImported');
  } catch (error) {
    importErrorMessage.value = errorText(error, t('importConfigFailed'));
  } finally {
    importingConfig.value = false;
  }
}

/** 为当前设备生成随机 UUID v4。 */
function generateRemoteDeviceId(): void {
  if (!config.value) return;
  config.value.remote.device_id = crypto.randomUUID();
}

/** 加载配置、打印机、纸张和任务历史，初始化页面状态。 */
async function loadConfig(): Promise<void> {
  loadingConfig.value = true;
  errorMessage.value = '';

  try {
    config.value = normalizeConfig(await getConfig());
    activePort.value = config.value.service.port;
    await Promise.all([refreshPrinters(), refreshTaskHistory()]);
  } catch (error) {
    errorMessage.value = errorText(error, t('loadConfigFailed'));
  } finally {
    loadingConfig.value = false;
  }
}

/** 从 Tauri 读取当前桌面应用版本。 */
async function loadAppVersion(): Promise<void> {
  try {
    appVersion.value = await getVersion();
  } catch {
    appVersion.value = '-';
  }
}

/** 刷新打印机列表，并在未配置时选择合适的默认打印机。 */
async function refreshPrinters(): Promise<void> {
  if (!config.value) return;
  loadingPrinters.value = true;
  errorMessage.value = '';

  try {
    printers.value = await fetchPrinters();
    if (!config.value.printing.default_printer) {
      config.value.printing.default_printer =
        printers.value.find((printer) => printer.is_default)?.name ??
        printers.value[0]?.name ??
        null;
    }
    await refreshPapers();
  } catch (error) {
    printers.value = [];
    papers.value = [];
    errorMessage.value = errorText(error, t('refreshPrintersFailed'));
  } finally {
    loadingPrinters.value = false;
  }
}

/** 刷新当前选中打印机的纸张选项。 */
async function refreshPapers(): Promise<void> {
  if (!config.value?.printing.default_printer) {
    papers.value = [];
    return;
  }

  loadingPapers.value = true;
  errorMessage.value = '';

  try {
    papers.value = await fetchPapers(config.value.printing.default_printer);
  } catch (error) {
    papers.value = [];
    errorMessage.value = errorText(error, t('refreshPapersFailed'));
  } finally {
    loadingPapers.value = false;
  }
}

/** 应用打印机选择，并重新加载对应纸张列表。 */
async function handlePrinterChange(value: string): Promise<void> {
  selectedPrinter.value = value;
  await refreshPapers();
}

/** 通过 Tauri 保存当前设置；端口变化时重启应用让新监听端口生效。 */
async function persistConfig(): Promise<void> {
  if (!config.value) return;
  saving.value = true;
  errorMessage.value = '';
  successMessage.value = '';

  try {
    const savedPort = config.value.service.port;
    const portChanged = activePort.value !== null && savedPort !== activePort.value;
    if (config.value.remote.enabled) {
      await testRemoteConnection(config.value);
    }
    config.value = normalizeConfig(await saveConfig(config.value));
    if (portChanged) {
      if (await isDebugBuild()) {
        successMessage.value = t('settingsSavedDev');
        return;
      }
      successMessage.value = t('settingsSavedRestarting');
      await relaunchApp();
      return;
    }
    successMessage.value = t('settingsSaved');
  } catch (error) {
    errorMessage.value = errorText(error, t('saveOrRestartFailed'));
  } finally {
    saving.value = false;
  }
}

/** 手动测试远程任务 URL 的 GET/POST 连通性。 */
async function handleTestRemoteConnection(): Promise<void> {
  if (!config.value || !config.value.remote.enabled) return;
  testingRemote.value = true;
  errorMessage.value = '';
  successMessage.value = '';

  try {
    await testRemoteConnection(config.value);
    successMessage.value = t('remoteConnectionPassed');
  } catch (error) {
    errorMessage.value = errorText(error, t('remoteConnectionFailed'));
  } finally {
    testingRemote.value = false;
  }
}

/** 使用当前 Agent 默认打印设置提交测试校准页。 */
async function handleTestPrint(): Promise<void> {
  if (!config.value || !canTestPrint.value) return;
  testingPrint.value = true;
  errorMessage.value = '';
  successMessage.value = '';

  try {
    await printTestPage(config.value);
    successMessage.value = t('testPrintSubmitted');
  } catch (error) {
    errorMessage.value = errorText(error, t('testPrintFailed'));
  } finally {
    testingPrint.value = false;
  }
}

/** 从本地 Agent 刷新任务历史。 */
async function refreshTaskHistory(): Promise<void> {
  confirmingClearTaskHistory.value = false;
  const requestId = ++taskHistoryRequestId;
  loadingTaskHistory.value = true;

  try {
    const nextTaskHistory = await getTaskHistory();
    if (requestId !== taskHistoryRequestId) return;

    taskHistory.value = nextTaskHistory;
    errorMessage.value = '';
    if (selectedTaskJobId.value) {
      const stillExists = taskHistory.value.some((item) => item.job_id === selectedTaskJobId.value);
      if (stillExists) {
        await selectTask(selectedTaskJobId.value);
      } else {
        selectedTaskJobId.value = null;
        selectedTaskEvents.value = [];
      }
    }
  } catch (error) {
    if (requestId !== taskHistoryRequestId) return;
    errorMessage.value = errorText(error, t('taskHistoryLoadFailed'));
  } finally {
    if (requestId === taskHistoryRequestId) {
      loadingTaskHistory.value = false;
    }
  }
}

/** 读取单个任务的状态事件。 */
async function selectTask(jobId: string): Promise<void> {
  const requestId = ++taskEventsRequestId;
  selectedTaskJobId.value = jobId;
  selectedTaskEvents.value = [];
  loadingTaskEvents.value = true;

  try {
    const nextEvents = await getTaskHistoryEvents(jobId);
    if (requestId !== taskEventsRequestId || selectedTaskJobId.value !== jobId) return;

    selectedTaskEvents.value = nextEvents;
    errorMessage.value = '';
  } catch (error) {
    if (requestId !== taskEventsRequestId || selectedTaskJobId.value !== jobId) return;
    errorMessage.value = errorText(error, t('taskStatusLoadFailed'));
  } finally {
    if (requestId === taskEventsRequestId && selectedTaskJobId.value === jobId) {
      loadingTaskEvents.value = false;
    }
  }
}

/** 清空本地任务历史。 */
async function handleClearTaskHistory(): Promise<void> {
  if (!confirmingClearTaskHistory.value) {
    confirmingClearTaskHistory.value = true;
    errorMessage.value = '';
    successMessage.value = '';
    return;
  }

  clearingTaskHistory.value = true;
  errorMessage.value = '';
  successMessage.value = '';

  try {
    await clearTaskHistory();
    taskHistoryRequestId++;
    taskEventsRequestId++;
    taskHistory.value = [];
    selectedTaskJobId.value = null;
    selectedTaskEvents.value = [];
    confirmingClearTaskHistory.value = false;
    successMessage.value = t('taskHistoryCleared');
  } catch (error) {
    confirmingClearTaskHistory.value = false;
    errorMessage.value = errorText(error, t('taskHistoryClearFailed'));
  } finally {
    clearingTaskHistory.value = false;
  }
}

/** 保存白名单，且不提交设置和远程面板中尚未确认的改动。 */
async function persistWhitelistChanges(
  previousSecurity: AgentConfig['security'],
): Promise<boolean> {
  if (!config.value) return false;
  savingWhitelist.value = true;
  errorMessage.value = '';
  successMessage.value = '';

  try {
    const persistedConfig = await getConfig();
    persistedConfig.security = {
      allowed_origins: [...config.value.security.allowed_origins],
      allowed_ips: [...config.value.security.allowed_ips],
    };
    const savedConfig = normalizeConfig(await saveConfig(persistedConfig));
    config.value.security = savedConfig.security;
    return true;
  } catch (error) {
    config.value.security = previousSecurity;
    errorMessage.value = errorText(error, t('saveOrRestartFailed'));
    return false;
  } finally {
    savingWhitelist.value = false;
  }
}

/** 把校验通过的浏览器 Origin 加入允许列表并立即保存。 */
async function addOrigin(): Promise<void> {
  if (!config.value) return;
  const origin = originDraft.value.trim();
  originErrorMessage.value = '';

  if (!origin) return;
  if (!isValidOrigin(origin)) {
    originErrorMessage.value = t('invalidOrigin');
    return;
  }
  if (config.value.security.allowed_origins.includes(origin)) return;

  const previousSecurity = {
    allowed_origins: [...config.value.security.allowed_origins],
    allowed_ips: [...config.value.security.allowed_ips],
  };
  config.value.security.allowed_origins.push(origin);
  originDraft.value = '';
  if (!(await persistWhitelistChanges(previousSecurity))) originDraft.value = origin;
}

/** 校验 Origin 字符串必须只包含协议和主机。 */
function isValidOrigin(value: string): boolean {
  try {
    const url = new URL(value);
    if (url.protocol !== 'http:' && url.protocol !== 'https:') return false;

    return `${url.protocol}//${url.host}` === value;
  } catch {
    return false;
  }
}

/** 从允许列表移除一个浏览器 Origin 并立即保存。 */
async function removeOrigin(origin: string): Promise<void> {
  if (!config.value) return;
  const previousSecurity = {
    allowed_origins: [...config.value.security.allowed_origins],
    allowed_ips: [...config.value.security.allowed_ips],
  };
  config.value.security.allowed_origins = config.value.security.allowed_origins.filter(
    (item) => item !== origin,
  );
  await persistWhitelistChanges(previousSecurity);
}

/** 规范化 IP 白名单，确保默认回环地址始终存在。 */
function normalizeAllowedIps(entries: string[]): string[] {
  const normalized = [REQUIRED_LOOPBACK_IP];
  for (const rawEntry of entries) {
    const entry = rawEntry.trim();
    if (!entry || entry === REQUIRED_LOOPBACK_IP) continue;
    if (!normalized.includes(entry)) normalized.push(entry);
  }

  return normalized;
}

/** 判断 IP 白名单项是否为不可删除的默认项。 */
function isFixedAllowedIp(entry: string): boolean {
  return entry === REQUIRED_LOOPBACK_IP;
}

/** 判断输入是否为禁止的任意地址项。 */
function isAnyAddressEntry(entry: string): boolean {
  return ['0.0.0.0', '::', '0.0.0.0/0', '::/0'].includes(entry);
}

/** 前端轻量校验 IP 或 CIDR，最终以后端校验为准。 */
function isValidAllowedIpEntry(value: string): boolean {
  const entry = value.trim();
  if (!entry || isAnyAddressEntry(entry)) return false;

  if (entry.includes('/')) {
    const [address, prefixText, extra] = entry.split('/');
    if (!address || !prefixText || extra !== undefined) return false;
    const prefix = Number(prefixText);
    if (!Number.isInteger(prefix)) return false;

    const maxPrefix = address.includes(':') ? 128 : 32;
    if (prefix <= 0 || prefix > maxPrefix) return false;

    return isValidIpAddress(address);
  }

  return isValidIpAddress(entry);
}

/** 前端基础 IP 格式检查，避免明显错误；后端负责完整 IPv6/CIDR 解析。 */
function isValidIpAddress(value: string): boolean {
  if (value.includes(':')) {
    return /^[0-9a-fA-F:]+$/.test(value) && value.includes(':');
  }

  const parts = value.split('.');
  return (
    parts.length === 4 &&
    parts.every((part) => {
      if (!/^\d+$/.test(part)) return false;
      const number = Number(part);
      return number >= 0 && number <= 255 && part === String(number);
    })
  );
}

/** 把校验通过的 IP 或 CIDR 加入允许列表并立即保存。 */
async function addAllowedIp(): Promise<void> {
  if (!config.value) return;
  const entry = ipDraft.value.trim();
  ipErrorMessage.value = '';

  if (!entry) return;
  if (!isValidAllowedIpEntry(entry)) {
    ipErrorMessage.value = isAnyAddressEntry(entry) ? t('invalidAnyIp') : t('invalidIp');
    return;
  }
  if (config.value.security.allowed_ips.includes(entry)) return;

  const previousSecurity = {
    allowed_origins: [...config.value.security.allowed_origins],
    allowed_ips: [...config.value.security.allowed_ips],
  };
  config.value.security.allowed_ips.push(entry);
  config.value.security.allowed_ips = normalizeAllowedIps(config.value.security.allowed_ips);
  ipDraft.value = '';
  if (!(await persistWhitelistChanges(previousSecurity))) ipDraft.value = entry;
}

/** 从 IP 白名单移除一个用户添加项并立即保存。 */
async function removeAllowedIp(entry: string): Promise<void> {
  if (!config.value) return;
  if (isFixedAllowedIp(entry)) {
    ipErrorMessage.value = t('loopbackFixed');
    return;
  }

  const previousSecurity = {
    allowed_origins: [...config.value.security.allowed_origins],
    allowed_ips: [...config.value.security.allowed_ips],
  };
  config.value.security.allowed_ips = normalizeAllowedIps(
    config.value.security.allowed_ips.filter((item) => item !== entry),
  );
  await persistWhitelistChanges(previousSecurity);
}

/** 格式化 RFC3339 时间用于展示。 */
function formatDateTime(value: string): string {
  const date = new Date(value);
  if (Number.isNaN(date.getTime())) return value;

  return date.toLocaleString();
}

/** 返回任务状态标签。 */
function taskStatusLabel(status: TaskHistoryStatus): string {
  const labels: Record<UiLanguage, Record<TaskHistoryStatus, string>> = {
    'zh-CN': {
      queued: '已排队',
      downloading: '下载中',
      printing: '提交中',
      submitted: '已提交系统队列',
      completed: '系统队列已完成',
      failed: '失败',
      unknown: '无法确认后续状态',
      cancelled: '已取消',
    },
    en: {
      queued: 'Queued',
      downloading: 'Downloading',
      printing: 'Submitting',
      submitted: 'Submitted to system queue',
      completed: 'System queue completed',
      failed: 'Failed',
      unknown: 'Unable to confirm next status',
      cancelled: 'Cancelled',
    },
  };

  return labels[currentLanguage.value][status];
}

/** 任务状态圆点颜色：失败红、完成绿、进行中蓝、待定琥珀、其余灰。 */
function taskStatusDotClass(status: TaskHistoryStatus): string {
  switch (status) {
    case 'failed':
      return 'bg-destructive';
    case 'submitted':
    case 'completed':
      return 'bg-emerald-500';
    case 'downloading':
    case 'printing':
      return 'bg-primary';
    case 'queued':
      return 'bg-amber-500';
    default:
      return 'bg-muted-foreground/50';
  }
}

/** 返回任务来源标签。 */
function taskSourceLabel(source: TaskHistorySource): string {
  const labels: Record<UiLanguage, Record<TaskHistorySource, string>> = {
    'zh-CN': {
      web_socket: '网页',
      remote: '远程',
      test: '测试',
    },
    en: {
      web_socket: 'Web',
      remote: 'Remote',
      test: 'Test',
    },
  };

  return labels[currentLanguage.value][source];
}

/** 格式化字节数用于更新下载进度展示。 */
function formatBytes(value: number): string {
  if (value < 1024) return `${value} B`;
  const kib = value / 1024;
  if (kib < 1024) return `${kib.toFixed(1)} KB`;

  return `${(kib / 1024).toFixed(1)} MB`;
}

/** 格式化毫米尺寸，设置页用整数毫米展示。 */
function formatMillimeters(value: number): string {
  return Math.round(value).toString();
}

/** 生成纸张下拉项文案，避免尺寸型名称重复显示。 */
function formatPaperLabel(paper: PaperInfo): string {
  const sizeLabel = `${formatMillimeters(paper.width_mm)} x ${formatMillimeters(paper.height_mm)} mm`;
  if (/^\d+(?:\.\d+)? x \d+(?:\.\d+)? mm$/.test(paper.name)) {
    return sizeLabel;
  }

  return `${paper.name} · ${sizeLabel}`;
}

/** 检查是否有可用的桌面应用更新。 */
async function checkForUpdate(): Promise<void> {
  updateStatus.value = 'checking';
  updateMessage.value = '';
  availableUpdate.value = null;
  updateInfo.value = null;
  updateProgress.value = {
    downloadedBytes: 0,
    contentLength: null,
  };

  try {
    const update = await checkForAppUpdate();
    if (!update) {
      updateStatus.value = 'not-available';
      updateMessage.value = t('latestVersion');
      return;
    }

    availableUpdate.value = update;
    updateInfo.value = toUpdateInfo(update);
    updateStatus.value = 'available';
    updateMessage.value = `${t('updateAvailablePrefix')}${update.version}`;
  } catch (error) {
    updateStatus.value = 'error';
    updateMessage.value = errorText(error, t('checkUpdateFailed'));
  }
}

/** 下载并安装当前可用的更新。 */
async function installAvailableUpdate(): Promise<void> {
  if (!availableUpdate.value) return;

  updateStatus.value = 'downloading';
  updateMessage.value = t('downloadingInstallingUpdate');
  updateProgress.value = {
    downloadedBytes: 0,
    contentLength: null,
  };

  try {
    updateProgress.value = await downloadAndInstallAppUpdate(availableUpdate.value, (progress) => {
      updateProgress.value = progress;
    });
    updateStatus.value = 'installed';
    updateMessage.value = t('updateInstalled');
  } catch (error) {
    updateStatus.value = 'error';
    updateMessage.value = errorText(error, t('installUpdateFailed'));
  }
}

/** 更新安装完成后重启应用。 */
async function restartAfterUpdate(): Promise<void> {
  try {
    await relaunchApp();
  } catch (error) {
    updateStatus.value = 'error';
    updateMessage.value = errorText(error, t('restartAppFailed'));
  }
}

/** 用默认浏览器打开项目仓库。 */
async function openGitHubRepository(): Promise<void> {
  try {
    await openUrl(GITHUB_REPOSITORY_URL);
  } catch (error) {
    updateStatus.value = 'error';
    updateMessage.value = errorText(error, t('openGithubFailed'));
  }
}

/** 用默认浏览器打开 GitHub Releases 页面。 */
async function openReleaseNotes(): Promise<void> {
  try {
    await openUrl(GITHUB_RELEASES_URL);
  } catch (error) {
    updateStatus.value = 'error';
    updateMessage.value = errorText(error, t('openReleaseNotesFailed'));
  }
}

/** 打开上游开源项目主页，保留 Apache-2.0 归属。 */
async function openUpstreamRepository(): Promise<void> {
  try {
    await openUrl(UPSTREAM_REPOSITORY_URL);
  } catch (error) {
    updateStatus.value = 'error';
    updateMessage.value = errorText(error, t('openGithubFailed'));
  }
}

/** 打开 Apache-2.0 许可证全文。 */
async function openLicenseFile(): Promise<void> {
  try {
    await openUrl(`${UPSTREAM_REPOSITORY_URL}/blob/main/LICENSE`);
  } catch (error) {
    updateStatus.value = 'error';
    updateMessage.value = errorText(error, t('openGithubFailed'));
  }
}

async function loadCliIntegrationStatus(): Promise<void> {
  try {
    cliIntegrationStatus.value = await getCliIntegrationStatus();
  } catch (error) {
    errorMessage.value = errorText(error, t('cliOperationFailed'));
  }
}

async function changeCliIntegration(action: 'install' | 'uninstall'): Promise<void> {
  changingCliIntegration.value = true;
  errorMessage.value = '';
  successMessage.value = '';
  try {
    cliIntegrationStatus.value =
      action === 'install' ? await installCliIntegration() : await uninstallCliIntegration();
    successMessage.value = t(action === 'install' ? 'cliInstalled' : 'cliUninstalled');
  } catch (error) {
    errorMessage.value = errorText(error, t('cliOperationFailed'));
  } finally {
    changingCliIntegration.value = false;
  }
}

applyTheme(themeMode.value);

const pageRef = ref<HTMLElement | null>(null);
const pageContentRef = ref<HTMLElement | null>(null);
const sidebarRef = ref<HTMLElement | null>(null);
let stopWindowFit: (() => void) | undefined;

onMounted(() => {
  // 首次加载页面时，先同步主题监听，再加载异步应用数据。
  setupThemeSync();
  if (pageRef.value && pageContentRef.value) {
    stopWindowFit = fitWindowToContent(pageRef.value, pageContentRef.value, {
      minHeight: () => (sidebarRef.value ? stackedHeight(sidebarRef.value) : 0),
    });
  }
  void loadConfig();
  void loadAppVersion();
  if (TDPRINT_SHOW_CLI) void loadCliIntegrationStatus();
});

onBeforeUnmount(() => {
  // 设置页面销毁时移除全局媒体查询监听器。
  colorSchemeQuery?.removeEventListener('change', handleSystemThemeChange);
  stopWindowFit?.();
});
</script>

<template>
  <div class="flex min-h-screen bg-background text-foreground">
    <aside
      ref="sidebarRef"
      class="sticky top-0 flex h-screen w-52 shrink-0 flex-col justify-between gap-6 border-r bg-sidebar p-3"
    >
      <div class="grid gap-5">
        <div class="flex items-center gap-2.5 px-2 pt-1">
          <img :src="appIcon" alt="" class="size-8 rounded-md" />
          <div class="min-w-0">
            <div class="text-sm leading-tight font-semibold">TdPrint</div>
            <div class="text-xs text-muted-foreground">v{{ currentAppVersion || '-' }}</div>
          </div>
        </div>

        <nav class="grid gap-0.5" :aria-label="t('settings')">
          <button
            v-for="item in navItems"
            :key="item.value"
            type="button"
            class="flex h-9 items-center gap-2.5 rounded-md px-2.5 text-sm transition-colors focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
            :class="
              activeTab === item.value
                ? 'bg-sidebar-accent font-medium text-sidebar-accent-foreground'
                : 'text-muted-foreground hover:bg-sidebar-accent/60 hover:text-foreground'
            "
            :aria-current="activeTab === item.value ? 'page' : undefined"
            @click="activeTab = item.value"
          >
            <component
              :is="item.icon"
              class="size-4"
              :class="activeTab === item.value ? 'text-primary' : ''"
            />
            {{ item.label }}
          </button>
        </nav>
      </div>

      <button
        type="button"
        data-testid="status-doctor-trigger"
        :data-state="serviceState"
        class="grid gap-1 rounded-lg border bg-card px-3 py-2.5 text-left shadow-xs transition-colors hover:bg-accent focus-visible:ring-2 focus-visible:ring-ring focus-visible:outline-none"
        :aria-label="t('doctor.open')"
        @click="doctorOpen = true"
      >
        <span class="flex items-center gap-2 text-sm font-medium">
          <span class="relative flex size-2.5">
            <span
              v-if="serviceState === 'ready'"
              class="absolute inline-flex size-full animate-ping rounded-full bg-emerald-500 opacity-40"
            />
            <span class="relative inline-flex size-2.5 rounded-full" :class="serviceDotClass" />
          </span>
          {{ statusLabel }}
        </span>
        <span class="text-xs text-muted-foreground">
          {{ t('localPort') }} {{ servicePort || '-' }}
        </span>
        <span class="text-xs text-muted-foreground">
          {{ serviceState === 'attention' ? t('serviceNeedsAttention') : t('serviceReadyHint') }}
        </span>
      </button>
    </aside>

    <main ref="pageRef" class="min-w-0 flex-1 px-6 py-5">
      <div ref="pageContentRef" class="mx-auto grid w-full max-w-3xl gap-5">
        <header class="flex items-start justify-between gap-4">
          <div class="min-w-0">
            <h1 class="text-xl font-semibold tracking-tight">{{ pageTitle }}</h1>
            <p class="mt-1 text-sm text-muted-foreground">{{ pageDescription }}</p>
          </div>
          <div class="flex shrink-0 flex-wrap items-center justify-end gap-2">
            <template v-if="activeTab === 'logs'">
              <Button
                variant="outline"
                size="sm"
                :disabled="loadingTaskHistory || clearingTaskHistory"
                @click="refreshTaskHistory"
              >
                <RefreshCw class="size-4" :class="{ 'animate-spin': loadingTaskHistory }" />
                {{ t('refresh') }}
              </Button>
              <Button
                :variant="confirmingClearTaskHistory ? 'destructive' : 'outline'"
                size="sm"
                :disabled="loadingTaskHistory || clearingTaskHistory || taskHistory.length === 0"
                @click="handleClearTaskHistory"
              >
                <Trash2 class="size-4" />
                {{ confirmingClearTaskHistory ? t('confirmClear') : t('clear') }}
              </Button>
              <Button
                variant="outline"
                size="sm"
                :disabled="exportingDiagnostics"
                @click="downloadDiagnostics"
              >
                <FileDown class="size-4" />
                {{ t('downloadLogs') }}
              </Button>
              <Button size="sm" :disabled="uploadingDiagnostics" @click="handleUploadDiagnostics">
                <Upload class="size-4" />
                {{ uploadingDiagnostics ? t('uploadingLogs') : t('uploadLogs') }}
              </Button>
            </template>
            <Button v-if="showsSaveButton" :disabled="!config || saving" @click="persistConfig">
              <Save class="size-4" />
              {{ saving ? t('saving') : t('save') }}
            </Button>
            <Button
              v-if="TDPRINT_SHOW_CONFIG_TRANSFER"
              variant="outline"
              :disabled="!config || exportingConfig"
              @click="openExportDialog"
            >
              <FileDown class="size-4" />
              {{ t('exportConfig') }}
            </Button>
            <Button
              v-if="TDPRINT_SHOW_CONFIG_TRANSFER"
              variant="outline"
              :disabled="!config || importingConfig"
              @click="openImportDialog"
            >
              <FileUp class="size-4" />
              {{ t('importConfig') }}
            </Button>
          </div>
        </header>

        <div v-if="errorMessage || successMessage" class="grid gap-2 text-sm">
          <Alert
            v-if="errorMessage"
            variant="error"
            class="grid grid-cols-[minmax(0,1fr)_auto] items-center gap-3"
          >
            <AlertDescription class="min-w-0 break-words">
              {{ errorMessage }}
            </AlertDescription>
            <Button
              variant="ghost"
              size="icon-sm"
              class="shrink-0 text-destructive hover:bg-destructive/15 hover:text-destructive"
              :aria-label="t('closeError')"
              @click="dismissMessage('error')"
            >
              <X class="size-4" />
            </Button>
          </Alert>
          <Alert
            v-if="successMessage"
            variant="success"
            class="grid grid-cols-[minmax(0,1fr)_auto] items-center gap-3"
          >
            <AlertDescription class="min-w-0 break-words">
              {{ successMessage }}
            </AlertDescription>
            <Button
              variant="ghost"
              size="icon-sm"
              class="shrink-0 text-emerald-800 hover:bg-emerald-500/15 hover:text-emerald-900 dark:text-emerald-200 dark:hover:text-emerald-100"
              :aria-label="t('closeSuccess')"
              @click="dismissMessage('success')"
            >
              <X class="size-4" />
            </Button>
          </Alert>
        </div>

        <div
          v-if="loadingConfig"
          class="rounded-lg border bg-card py-12 text-center text-sm text-muted-foreground"
        >
          {{ t('loadingSettings') }}
        </div>

        <template v-else-if="config">
          <!-- 打印设置 -->
          <div v-if="activeTab === 'settings'" class="grid gap-5">
            <SettingSection :title="t('sectionPrinter')">
              <SettingRow
                :label="t('defaultPrinter')"
                :description="t('defaultPrinterHint')"
                for="default-printer"
              >
                <Select
                  :model-value="selectedPrinter"
                  @update:model-value="handlePrinterChange(String($event))"
                >
                  <SelectTrigger id="default-printer" class="w-72">
                    <SelectValue :placeholder="t('selectPrinter')" />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem
                      v-for="printer in printers"
                      :key="printer.name"
                      :value="printer.name"
                    >
                      {{ printer.name }}{{ printer.is_default ? ` (${t('systemDefault')})` : '' }}
                    </SelectItem>
                  </SelectContent>
                </Select>
                <Button
                  variant="outline"
                  size="icon"
                  :disabled="loadingPrinters"
                  :aria-label="t('refresh')"
                  :title="t('refresh')"
                  @click="refreshPrinters"
                >
                  <RefreshCw class="size-4" :class="{ 'animate-spin': loadingPrinters }" />
                </Button>
              </SettingRow>
              <SettingRow :label="t('testPrint')" :description="t('testPrintHint')">
                <Button
                  variant="outline"
                  :disabled="!canTestPrint || testingPrint"
                  @click="handleTestPrint"
                >
                  <Printer class="size-4" />
                  {{ testingPrint ? t('submitting') : t('testPrint') }}
                </Button>
              </SettingRow>
            </SettingSection>

            <SettingSection :title="t('sectionPaper')">
              <SettingRow :label="t('defaultPaper')" for="default-paper">
                <template #description>
                  {{
                    loadingPapers
                      ? t('loadingPapers')
                      : papers.length
                        ? t('paperListReady')
                        : t('paperListEmpty')
                  }}
                </template>
                <Select
                  :model-value="selectedPaper"
                  @update:model-value="selectedPaper = String($event)"
                >
                  <SelectTrigger id="default-paper" class="w-72">
                    <SelectValue :placeholder="t('selectPaper')" />
                  </SelectTrigger>
                  <SelectContent>
                    <SelectItem value="custom"> {{ t('customSize') }} </SelectItem>
                    <SelectItem v-for="paper in papers" :key="paper.id" :value="paper.id">
                      {{ formatPaperLabel(paper) }}
                    </SelectItem>
                  </SelectContent>
                </Select>
              </SettingRow>
              <SettingRow
                :label="t('paperSize')"
                :description="t('paperSizeHint')"
                for="paper-width"
              >
                <Input
                  id="paper-width"
                  class="w-24 text-right"
                  type="number"
                  min="1"
                  step="0.1"
                  :aria-label="t('widthMm')"
                  :model-value="config.printing.default_paper?.width_mm ?? DEFAULT_PAPER.width_mm"
                  @update:model-value="setPaperDimension('width_mm', $event)"
                />
                <span class="text-sm text-muted-foreground">×</span>
                <Input
                  id="paper-height"
                  class="w-24 text-right"
                  type="number"
                  min="1"
                  step="0.1"
                  :aria-label="t('heightMm')"
                  :model-value="config.printing.default_paper?.height_mm ?? DEFAULT_PAPER.height_mm"
                  @update:model-value="setPaperDimension('height_mm', $event)"
                />
                <span class="w-7 text-sm text-muted-foreground">mm</span>
              </SettingRow>
            </SettingSection>

            <SettingSection :title="t('sectionService')">
              <SettingRow :label="t('localPort')" for="service-port">
                <template #description>
                  <template v-if="hasPendingPortChange">
                    {{ t('portPendingPrefix') }} {{ activePort }}{{ t('portPendingSuffix') }}
                  </template>
                  <template v-else>{{ t('localPortHint') }}</template>
                </template>
                <Input
                  id="service-port"
                  class="w-28 text-right"
                  type="number"
                  :min="MIN_SERVICE_PORT"
                  :max="MAX_SERVICE_PORT"
                  :model-value="config.service.port"
                  @update:model-value="setPort"
                />
              </SettingRow>
              <SettingRow :label="t('autostart')" :description="t('autostartHint')" for="autostart">
                <Switch id="autostart" v-model="config.app.autostart" />
              </SettingRow>
            </SettingSection>

            <SettingSection :title="t('sectionAppearance')">
              <SettingRow :label="t('theme')">
                <div
                  class="grid w-80 grid-cols-3 gap-1 rounded-lg bg-muted p-1"
                  role="group"
                  :aria-label="t('theme')"
                >
                  <button
                    type="button"
                    :class="themeOptionClass('light')"
                    :aria-pressed="themeMode === 'light'"
                    @click="setThemeMode('light')"
                  >
                    <Sun class="size-4" />
                    <span>{{ t('light') }}</span>
                  </button>
                  <button
                    type="button"
                    :class="themeOptionClass('dark')"
                    :aria-pressed="themeMode === 'dark'"
                    @click="setThemeMode('dark')"
                  >
                    <Moon class="size-4" />
                    <span>{{ t('dark') }}</span>
                  </button>
                  <button
                    type="button"
                    :class="themeOptionClass('system')"
                    :aria-pressed="themeMode === 'system'"
                    @click="setThemeMode('system')"
                  >
                    <Monitor class="size-4" />
                    <span>{{ t('system') }}</span>
                  </button>
                </div>
              </SettingRow>
              <SettingRow :label="t('language')">
                <div
                  class="grid w-80 grid-cols-2 gap-1 rounded-lg bg-muted p-1"
                  role="group"
                  :aria-label="t('language')"
                >
                  <button
                    type="button"
                    :class="languageOptionClass('zh-CN')"
                    :aria-pressed="currentLanguage === 'zh-CN'"
                    @click="setLanguage('zh-CN')"
                  >
                    <span>{{ t('chinese') }}</span>
                  </button>
                  <button
                    type="button"
                    :class="languageOptionClass('en')"
                    :aria-pressed="currentLanguage === 'en'"
                    @click="setLanguage('en')"
                  >
                    <span>{{ t('english') }}</span>
                  </button>
                </div>
              </SettingRow>
            </SettingSection>

            <CliIntegrationRow
              v-if="TDPRINT_SHOW_CLI && cliIntegrationStatus"
              :status="cliIntegrationStatus"
              :loading="changingCliIntegration"
              @install="changeCliIntegration('install')"
              @uninstall="changeCliIntegration('uninstall')"
            />
          </div>

          <!-- 任务记录 -->
          <div v-if="activeTab === 'logs'" class="grid gap-4">
            <div class="overflow-hidden rounded-lg border bg-card shadow-xs">
              <ScrollArea class="h-[280px]">
                <Table>
                  <TableHeader class="sticky top-0 z-10 bg-card">
                    <TableRow>
                      <TableHead class="w-[150px] pl-4"> {{ t('time') }} </TableHead>
                      <TableHead class="w-[150px]"> {{ t('status') }} </TableHead>
                      <TableHead class="w-[200px]"> {{ t('job') }} </TableHead>
                      <TableHead> {{ t('message') }} </TableHead>
                    </TableRow>
                  </TableHeader>
                  <TableBody>
                    <TableEmpty v-if="taskHistory.length === 0" :colspan="4">
                      {{ loadingTaskHistory ? t('loadingTasks') : t('noTasks') }}
                    </TableEmpty>
                    <TableRow
                      v-for="entry in taskHistory"
                      v-else
                      :key="entry.job_id"
                      class="cursor-pointer"
                      :class="{
                        'bg-primary/8 hover:bg-primary/10': selectedTaskJobId === entry.job_id,
                      }"
                      @click="selectTask(entry.job_id)"
                    >
                      <TableCell class="pl-4 whitespace-nowrap text-muted-foreground">
                        {{ formatDateTime(entry.updated_at) }}
                      </TableCell>
                      <TableCell>
                        <span class="inline-flex items-center gap-1.5 text-sm">
                          <span
                            class="size-2 shrink-0 rounded-full"
                            :class="taskStatusDotClass(entry.current_status)"
                          />
                          {{ taskStatusLabel(entry.current_status) }}
                        </span>
                      </TableCell>
                      <TableCell class="max-w-[200px]">
                        <div class="truncate font-mono text-xs">{{ entry.job_id }}</div>
                        <div class="truncate text-xs text-muted-foreground">
                          {{ entry.printer_name ?? '-' }} · {{ taskSourceLabel(entry.source) }}
                        </div>
                      </TableCell>
                      <TableCell class="min-w-[160px] whitespace-normal wrap-anywhere text-sm">
                        {{ entry.current_message ?? '-' }}
                      </TableCell>
                    </TableRow>
                  </TableBody>
                </Table>
              </ScrollArea>
            </div>

            <div class="overflow-hidden rounded-lg border bg-card shadow-xs">
              <div class="flex min-w-0 items-baseline justify-between gap-3 border-b px-4 py-2.5">
                <div class="truncate text-sm font-medium">
                  {{ selectedTask?.job_id ?? t('taskDetails') }}
                </div>
                <div v-if="selectedTask" class="shrink-0 text-xs text-muted-foreground">
                  {{ selectedTask.printer_name ?? '-' }} · {{ selectedTask.paper_name ?? '-' }} ·
                  {{ selectedTask.copies ?? '-' }} {{ t('copiesUnit') }}
                </div>
              </div>
              <ScrollArea class="h-[180px]">
                <div v-if="!selectedTaskJobId" class="px-4 py-6 text-sm text-muted-foreground">
                  {{ t('taskDetailsHint') }}
                </div>
                <div v-else-if="loadingTaskEvents" class="px-4 py-6 text-sm text-muted-foreground">
                  {{ t('loadingStatus') }}
                </div>
                <div
                  v-else-if="selectedTaskEvents.length === 0"
                  class="px-4 py-6 text-sm text-muted-foreground"
                >
                  {{ t('noStatusRecords') }}
                </div>
                <ol v-else class="grid gap-0 px-4 py-3">
                  <li
                    v-for="(event, index) in selectedTaskEvents"
                    :key="event.id"
                    class="relative grid grid-cols-[auto_minmax(0,1fr)] gap-x-3 pb-3 last:pb-0"
                  >
                    <span class="relative flex w-2 justify-center">
                      <span
                        class="mt-1.5 size-2 rounded-full"
                        :class="taskStatusDotClass(event.status)"
                      />
                      <span
                        v-if="index < selectedTaskEvents.length - 1"
                        class="absolute top-4 bottom-[-0.25rem] w-px bg-border"
                      />
                    </span>
                    <div class="min-w-0">
                      <div class="flex flex-wrap items-baseline gap-2">
                        <span class="text-sm font-medium">{{ taskStatusLabel(event.status) }}</span>
                        <span class="text-xs text-muted-foreground">
                          {{ formatDateTime(event.occurred_at) }}
                        </span>
                      </div>
                      <div v-if="event.message" class="text-sm break-words text-muted-foreground">
                        {{ event.message }}
                      </div>
                    </div>
                  </li>
                </ol>
              </ScrollArea>
            </div>
          </div>

          <!-- 关于 -->
          <div v-if="activeTab === 'updates'" class="grid gap-5">
            <div class="rounded-lg border bg-card p-5 shadow-xs">
              <div class="flex items-center gap-4">
                <img :src="appIcon" alt="" class="size-14 rounded-xl" />
                <div class="min-w-0 flex-1">
                  <div class="flex flex-wrap items-center gap-2">
                    <h2 class="text-lg font-semibold">TdPrint</h2>
                    <Badge variant="secondary">{{ t('version') }} v{{ currentAppVersion }}</Badge>
                  </div>
                  <p class="mt-1 text-sm text-muted-foreground">{{ t('aboutDescription') }}</p>
                </div>
                <div class="flex shrink-0 flex-wrap justify-end gap-2">
                  <Button
                    v-if="TDPRINT_SHOW_REPOSITORY_LINKS"
                    variant="outline"
                    @click="openGitHubRepository"
                  >
                    <ExternalLink class="size-4" />
                    GitHub
                  </Button>
                  <Button
                    v-if="TDPRINT_SHOW_REPOSITORY_LINKS"
                    variant="outline"
                    @click="openReleaseNotes"
                  >
                    <ExternalLink class="size-4" />
                    {{ t('releaseNotes') }}
                  </Button>
                </div>
              </div>
            </div>

            <SettingSection :title="t('checkUpdates')">
              <div class="grid gap-3 px-4 py-3">
                <div class="flex items-center justify-between gap-4">
                  <p
                    class="min-w-0 text-sm"
                    :class="{
                      'font-medium text-primary': updateStatus === 'available',
                      'text-destructive': updateStatus === 'error',
                      'text-muted-foreground':
                        updateStatus !== 'available' && updateStatus !== 'error',
                    }"
                  >
                    <span v-if="updateStatus === 'available'">
                      {{ t('updateAvailablePrefix') }}{{ availableUpdateVersion }}
                    </span>
                    <span v-else-if="updateMessage">{{ updateMessage }}</span>
                    <span v-else>{{ t('updateStatusIdle') }}</span>
                  </p>
                  <div class="flex shrink-0 gap-2">
                    <Button
                      variant="outline"
                      :disabled="checkingUpdate || installingUpdate"
                      @click="checkForUpdate"
                    >
                      <RefreshCw class="size-4" :class="{ 'animate-spin': checkingUpdate }" />
                      {{ checkingUpdate ? t('checking') : t('checkUpdates') }}
                    </Button>
                    <Button
                      v-if="availableUpdate && updateStatus !== 'installed'"
                      :disabled="installingUpdate"
                      @click="installAvailableUpdate"
                    >
                      <Download class="size-4" />
                      {{ updateButtonLabel }}
                    </Button>
                    <Button v-if="updateStatus === 'installed'" @click="restartAfterUpdate">
                      <RotateCw class="size-4" />
                      {{ t('restartApp') }}
                    </Button>
                  </div>
                </div>

                <div v-if="installingUpdate" class="grid gap-1.5">
                  <div class="h-1.5 overflow-hidden rounded-full bg-muted">
                    <div
                      class="h-full rounded-full bg-primary transition-all"
                      :style="{ width: `${updateProgressPercent}%` }"
                    />
                  </div>
                  <p class="text-xs text-muted-foreground">{{ updateProgressText }}</p>
                </div>

                <div v-if="updateInfo?.body" class="grid gap-1.5">
                  <div class="text-xs font-medium text-muted-foreground">
                    {{ t('updateNotes') }}
                  </div>
                  <div
                    class="max-h-40 overflow-auto rounded-md bg-muted/60 px-3 py-2 text-sm whitespace-pre-wrap"
                  >
                    {{ updateInfo.body }}
                  </div>
                </div>
              </div>
            </SettingSection>

            <div data-testid="about-license" class="grid gap-1 px-1 text-xs text-muted-foreground">
              <p>{{ t('licenseNotice') }}</p>
              <p>{{ t('licenseThirdParty') }}</p>
              <div v-if="TDPRINT_SHOW_REPOSITORY_LINKS" class="flex flex-wrap gap-2 pt-1">
                <Button variant="outline" size="sm" @click="openUpstreamRepository">
                  <ExternalLink class="size-4" />
                  {{ t('upstreamRepository') }}
                </Button>
                <Button variant="outline" size="sm" @click="openLicenseFile">
                  <ExternalLink class="size-4" />
                  {{ t('viewLicense') }}
                </Button>
              </div>
            </div>
          </div>

          <!-- 以下页面在 TdPrint 里隐藏（tdprint.ts 的 TDPRINT_SHOW_* 开关），保留上游代码便于以后开放。 -->
          <div v-if="TDPRINT_SHOW_REMOTE && activeTab === 'remote'">
            <Card>
              <CardContent class="grid gap-5">
                <div class="flex items-center justify-between gap-3">
                  <Label for="remote-enabled">{{ t('enableRemoteTasks') }}</Label>
                  <Switch id="remote-enabled" v-model="config.remote.enabled" />
                </div>
                <div class="grid gap-2 md:grid-cols-[minmax(0,1fr)_auto] md:items-end">
                  <div class="grid min-w-0 gap-2">
                    <Label for="remote-url">{{ t('taskUrl') }}</Label>
                    <Input
                      id="remote-url"
                      type="url"
                      placeholder="https://api.example.com/print-task"
                      :model-value="config.remote.endpoint_url ?? ''"
                      @update:model-value="setRemoteString('endpoint_url', $event)"
                    />
                  </div>
                  <Button
                    class="whitespace-nowrap"
                    variant="outline"
                    :disabled="!config.remote.enabled || testingRemote"
                    @click="handleTestRemoteConnection"
                  >
                    <RefreshCw class="size-4" :class="{ 'animate-spin': testingRemote }" />
                    {{ testingRemote ? t('testing') : t('testConnection') }}
                  </Button>
                </div>

                <div class="grid gap-2">
                  <Label for="remote-token">Authorization Bearer Token</Label>
                  <Input
                    id="remote-token"
                    type="password"
                    autocomplete="off"
                    :model-value="config.remote.bearer_token ?? ''"
                    @update:model-value="setRemoteString('bearer_token', $event)"
                  />
                </div>

                <div class="grid gap-4 md:grid-cols-2">
                  <div class="grid gap-2">
                    <Label for="remote-device-id">Device ID</Label>
                    <div class="flex gap-2">
                      <Input
                        id="remote-device-id"
                        class="min-w-0 flex-1"
                        :model-value="config.remote.device_id ?? ''"
                        @update:model-value="setRemoteString('device_id', $event)"
                      />
                      <Button
                        class="whitespace-nowrap"
                        variant="outline"
                        type="button"
                        @click="generateRemoteDeviceId"
                      >
                        <Shuffle class="size-4" />
                        {{ t('randomGenerate') }}
                      </Button>
                    </div>
                  </div>
                  <div class="grid gap-2">
                    <Label for="remote-device-name">Device Name</Label>
                    <Input
                      id="remote-device-name"
                      :model-value="config.remote.device_name ?? ''"
                      @update:model-value="setRemoteString('device_name', $event)"
                    />
                  </div>
                </div>

                <div class="grid gap-4 md:grid-cols-2">
                  <div class="grid gap-2">
                    <Label for="remote-poll-interval">{{ t('pollIntervalSeconds') }}</Label>
                    <Input
                      id="remote-poll-interval"
                      type="number"
                      :min="MIN_REMOTE_POLL_INTERVAL_SECONDS"
                      :model-value="config.remote.poll_interval_seconds"
                      @update:model-value="setRemoteNumber('poll_interval_seconds', $event)"
                    />
                  </div>
                  <div class="grid gap-2">
                    <Label for="remote-max-retries">{{ t('reportRetries') }}</Label>
                    <Input
                      id="remote-max-retries"
                      type="number"
                      :min="MIN_REMOTE_MAX_REPORT_RETRIES"
                      :model-value="config.remote.max_report_retries"
                      @update:model-value="setRemoteNumber('max_report_retries', $event)"
                    />
                  </div>
                </div>
              </CardContent>
            </Card>
          </div>

          <div v-if="TDPRINT_SHOW_WHITELISTS && activeTab === 'website-whitelist'">
            <Card>
              <CardContent class="grid gap-4">
                <form class="flex items-start gap-2" @submit.prevent="addOrigin">
                  <div class="grid flex-1 gap-1">
                    <Input
                      v-model="originDraft"
                      placeholder="https://example.com"
                      autocomplete="off"
                      :aria-invalid="originErrorMessage ? 'true' : 'false'"
                    />
                    <p v-if="originErrorMessage" class="text-xs text-destructive">
                      {{ originErrorMessage }}
                    </p>
                  </div>
                  <Button type="submit" :disabled="savingWhitelist"> {{ t('add') }} </Button>
                </form>
                <div class="grid gap-2">
                  <div
                    v-for="origin in visibleAllowedOrigins(config.security.allowed_origins)"
                    :key="origin"
                    class="flex items-center justify-between rounded-md border px-3 py-2 text-sm"
                  >
                    <span class="truncate">{{ origin }}</span>
                    <Button
                      variant="ghost"
                      size="icon-sm"
                      :aria-label="t('deleteOrigin')"
                      :disabled="savingWhitelist"
                      @click="removeOrigin(origin)"
                    >
                      <Trash2 class="size-4" />
                    </Button>
                  </div>
                  <p
                    v-if="visibleAllowedOrigins(config.security.allowed_origins).length === 0"
                    class="rounded-md border border-dashed px-3 py-6 text-center text-sm text-muted-foreground"
                  >
                    {{ t('noWhitelistOrigins') }}
                  </p>
                </div>
              </CardContent>
            </Card>
          </div>

          <div v-if="TDPRINT_SHOW_WHITELISTS && activeTab === 'ip-whitelist'">
            <Card>
              <CardContent class="grid gap-4">
                <form class="flex items-start gap-2" @submit.prevent="addAllowedIp">
                  <div class="grid flex-1 gap-1">
                    <Input
                      v-model="ipDraft"
                      :placeholder="t('ipPlaceholder')"
                      autocomplete="off"
                      :aria-invalid="ipErrorMessage ? 'true' : 'false'"
                    />
                    <p v-if="ipErrorMessage" class="text-xs text-destructive">
                      {{ ipErrorMessage }}
                    </p>
                  </div>
                  <Button type="submit" :disabled="savingWhitelist"> {{ t('add') }} </Button>
                </form>
                <div class="grid gap-2">
                  <div
                    v-for="entry in visibleAllowedIps(config.security.allowed_ips)"
                    :key="entry"
                    class="flex items-center justify-between gap-3 rounded-md border px-3 py-2 text-sm"
                  >
                    <span class="truncate">{{ entry }}</span>
                    <Button
                      v-if="!isFixedAllowedIp(entry)"
                      variant="ghost"
                      size="icon-sm"
                      :aria-label="t('deleteIpWhitelist')"
                      :disabled="savingWhitelist"
                      @click="removeAllowedIp(entry)"
                    >
                      <Trash2 class="size-4" />
                    </Button>
                    <Badge v-else variant="secondary"> {{ t('default') }} </Badge>
                  </div>
                </div>
              </CardContent>
            </Card>
          </div>
        </template>
      </div>
    </main>

    <div
      v-if="showExportDialog"
      data-window-fit-overlay
      class="fixed inset-0 z-50 grid place-items-center bg-background/80 p-4 backdrop-blur-sm"
    >
      <Card class="w-full max-w-lg">
        <CardHeader class="pb-3">
          <CardTitle class="text-base">{{ t('exportConfig') }}</CardTitle>
        </CardHeader>
        <CardContent class="grid gap-4">
          <div class="grid gap-3">
            <label class="flex items-center gap-2 text-sm">
              <input v-model="exportOptions.service_port" type="checkbox" />
              {{ t('localPort') }}
            </label>
            <label class="flex items-center gap-2 text-sm">
              <input v-model="exportOptions.allowed_origins" type="checkbox" />
              {{ t('websiteWhitelist') }}
            </label>
            <label class="flex items-center gap-2 text-sm">
              <input v-model="exportOptions.allowed_ips" type="checkbox" />
              {{ t('ipWhitelist') }}
            </label>
            <label class="flex items-center gap-2 text-sm">
              <input v-model="exportOptions.remote_enabled" type="checkbox" />
              {{ t('remoteTaskSwitch') }}
            </label>
            <label class="flex items-center gap-2 text-sm">
              <input v-model="exportOptions.remote_endpoint_url" type="checkbox" />
              {{ t('remoteTaskUrl') }}
            </label>
            <label class="flex items-center gap-2 text-sm">
              <input v-model="exportOptions.remote_bearer_token" type="checkbox" />
              {{ t('remoteTaskAuthorizationToken') }}
            </label>
            <label class="flex items-center gap-2 text-sm">
              <input v-model="exportOptions.remote_poll_interval_seconds" type="checkbox" />
              {{ t('pollInterval') }}
            </label>
            <label class="flex items-center gap-2 text-sm">
              <input v-model="exportOptions.remote_max_report_retries" type="checkbox" />
              {{ t('reportRetries') }}
            </label>
          </div>

          <div class="grid gap-2">
            <Label for="export-password">{{ t('password') }}</Label>
            <Input id="export-password" v-model="exportPassword" type="password" />
          </div>

          <Alert v-if="showEmptyPasswordTokenConfirm" variant="warning">
            <AlertDescription>
              {{ t('exportEmptyPasswordWarning') }}
            </AlertDescription>
          </Alert>

          <div class="flex flex-wrap justify-end gap-2">
            <Button variant="outline" :disabled="exportingConfig" @click="showExportDialog = false">
              {{ t('cancel') }}
            </Button>
            <Button
              v-if="showEmptyPasswordTokenConfirm"
              variant="outline"
              :disabled="exportingConfig"
              @click="confirmEmptyPasswordExport"
            >
              {{ t('confirmEmptyPasswordExport') }}
            </Button>
            <Button :disabled="exportingConfig" @click="handleExportConfig">
              {{ exportingConfig ? t('exporting') : t('export') }}
            </Button>
          </div>
        </CardContent>
      </Card>
    </div>

    <div
      v-if="showImportDialog"
      data-window-fit-overlay
      class="fixed inset-0 z-50 grid place-items-center bg-background/80 p-4 backdrop-blur-sm"
    >
      <div class="flex max-h-full w-full items-center justify-center">
        <Card class="flex max-h-[calc(100vh-2rem)] w-full max-w-xl flex-col">
          <CardHeader class="shrink-0 pb-3">
            <CardTitle class="text-base">{{ t('importConfig') }}</CardTitle>
          </CardHeader>
          <CardContent class="flex min-h-0 flex-1 flex-col gap-4">
            <div class="grid gap-2">
              <Label for="import-path">{{ t('configFile') }}</Label>
              <div class="flex gap-2">
                <Input id="import-path" class="min-w-0 flex-1" :model-value="importPath" readonly />
                <Button
                  variant="outline"
                  :disabled="previewingConfigImport"
                  @click="chooseImportFile"
                >
                  {{ t('choose') }}
                </Button>
              </div>
            </div>

            <div class="grid gap-2">
              <Label for="import-password">{{ t('password') }}</Label>
              <Input
                id="import-password"
                v-model="importPassword"
                type="password"
                @update:model-value="resetImportPreview"
              />
            </div>

            <Alert v-if="importErrorMessage" variant="error">
              <AlertDescription class="min-w-0 break-words">
                {{ importErrorMessage }}
              </AlertDescription>
            </Alert>

            <div
              v-if="importPreview"
              class="flex min-h-0 flex-col gap-2 rounded-md border bg-muted/20 p-3"
            >
              <div class="shrink-0 text-sm font-medium">{{ t('importChanges') }}</div>
              <div v-if="importPreview.items.length === 0" class="text-sm text-muted-foreground">
                {{ t('noImportChanges') }}
              </div>
              <div v-else class="grid max-h-[35vh] min-h-0 gap-2 overflow-y-auto pr-1">
                <div v-for="item in importPreview.items" :key="item.key" class="grid gap-1 text-sm">
                  <div class="font-medium">{{ item.label }}</div>
                  <div class="break-words text-muted-foreground">
                    {{ item.current }} -> {{ item.next }}
                  </div>
                </div>
              </div>
            </div>

            <div class="flex shrink-0 flex-wrap justify-end gap-2">
              <Button
                variant="outline"
                :disabled="previewingConfigImport || importingConfig"
                @click="showImportDialog = false"
              >
                {{ t('cancel') }}
              </Button>
              <Button
                variant="outline"
                :disabled="!importPath || previewingConfigImport || importingConfig"
                @click="handlePreviewConfigImport"
              >
                {{ previewingConfigImport ? t('previewing') : t('preview') }}
              </Button>
              <Button
                :disabled="
                  !importPreview ||
                  importPreview.items.length === 0 ||
                  previewingConfigImport ||
                  importingConfig
                "
                @click="handleImportConfig"
              >
                {{ importingConfig ? t('importing') : t('confirmImport') }}
              </Button>
            </div>
          </CardContent>
        </Card>
      </div>
    </div>
    <StatusDoctorSheet v-model:open="doctorOpen" @status-change="doctorNeedsAttention = $event" />
  </div>
</template>
