# 交接文档

更新于 2026-12-07。

## 背景

旧版 TdPrint 是 `bcdws/print-bridge`：Tauri 2 + Rust + Vue 3，fork 自 vergil-lai/print-bridge，最新发布版本 v0.2.11。它在 WSL 里的路径是 `/home/zx/work/print-bridge`，下文称"旧仓库"。旧版有两个问题：

1. **Rust 编译太慢**：改一行要等几分钟，Windows 安装包只能走 CI 构建。
2. **部分标签机驱动选不到纸张**：现场一台 `LABEL` 打印机读不到纸张列表，状态检测却显示正常。测试打印报
   `paper not found: 100 x 150 mm; configure this paper size ... in the Windows printer driver first`。
   原因是旧版从系统表单（EnumFormsW）出发逐个校验纸张，这个驱动"新建标签"建的纸全被过滤掉了。

所以改用 .NET 10 + WPF + WebView2 重写，界面复用旧版的 Vue 代码。目标是**只移植现有功能**：对 ERP、PDA 和老用户来说，什么都不用改。

## 当前状态（2026-12-07）：打印协议已移植，界面已接上

- `dotnet build` 0 警告，`dotnet test` 107 个全过；`web/` 的 `pnpm test`（21 个）、`lint`、`format:check`、`build` 全过。
- 界面已搬到 `web/`，在 WebView2 里跑起来：打印机、纸张、状态检测、任务页都正常。
- WebSocket 六种消息全部实现，已用真实 WebSocket 客户端对运行中的程序验证过状态推送顺序、重复任务、Origin 拒绝（只用了打不到真打印机的任务，**还没有真机打印过**）。
- **HTML 打印（html / raw-html）按需求暂不做**：协议照常接收和校验，任务以 failed 结束，原因「TdPrint 暂不支持 HTML 打印，请转换为 PDF 后打印」。以后要做，可以用 WebView2 的 `PrintToPdfAsync`，资源访问限制参考旧仓库 `crates/runtime/src/html/resource_policy.rs`。
- 代码在 `bcdws/print-bridge` 的 `dotnet` 分支（与 Tauri 版 `main` 是两条独立历史，`main` 不动）。
- 界面按需求隐藏了网站白名单、IP 白名单 Tab（业务域名已内置，PDA 走令牌）和导出 / 导入配置按钮（`web/src/tdprint.ts` 的 `TDPRINT_SHOW_WHITELISTS`、`TDPRINT_SHOW_CONFIG_TRANSFER`）。配置文件里已有的白名单照常生效。
- 窗口高度跟随内容（`web/src/window-fit.ts` → `window_fit_content`），用户手动拖动改过大小后不再自动调整。

### 日志、诊断、更新（已完成）

| 文件 | 内容 |
| --- | --- |
| `src/TdPrint.Core/Diagnostics/DiagnosticsReport.cs` | 诊断日志 txt：系统信息、配置（不含凭据）、打印机、状态检测、最近任务、最新 2 MB 应用日志。「下载日志」（`tdprint_export_diagnostics`）和「上传日志」共用 |
| `src/TdPrint.Core/Diagnostics/LogUploader.cs` | 「上传日志」（`tdprint_upload_diagnostics`）：手动点击才上传，写到私有仓库 `bcdws/tdprint-logs` 的 `logs/{计算机名}/{时间}.txt`。令牌由构建环境变量 `TDPRINT_LOG_UPLOAD_TOKEN` 注入（fine-grained，只授权该仓库 Contents 读写），没注入时提示改用下载 |
| `src/TdPrint.App/Program.cs`、`VelopackUpdater.cs` | 安装版（Velopack，packId `TdPrintApp`，装在 `%LOCALAPPDATA%\TdPrintApp`，不需要管理员权限）：入口先交给 `VelopackApp` 处理安装 / 更新 / 卸载参数（卸载时去掉开机自启）；「检查更新」走 Velopack 的 GitHub 源，支持增量包 |
| `src/TdPrint.Core/Updates/IAppUpdater.cs` | 更新接口：安装版由 App 换成 VelopackUpdater，解压运行的便携版用 GitHubUpdater |
| `src/TdPrint.Core/Updates/GitHubUpdater.cs` | 便携版「检查更新」：读 `bcdws/print-bridge` 的 latest release，附件 `TdPrint-{版本}-win-x64.zip`；下载时校验大小和 GitHub 记录的 SHA-256，解压到 `%LOCALAPPDATA%\com.td.printbridge\updates\` |
| `src/TdPrint.App/UpdateApplier.cs` | 点「重启」时写 PowerShell 脚本：等 TdPrint 退出，robocopy 覆盖安装目录，再启动；结果写 `updates\update.log`。安装目录要有写权限（不要放 Program Files） |
| `scripts/publish.ps1` | 构建便携版 zip 和 Velopack 安装器（`publish\installer\`，vpk 版本固定在 `dotnet-tools.json`，与 Velopack NuGet 包同版本）；`-RequireTokens` 缺令牌时失败，`-DeltaFromGitHub` 下载上一版生成增量包 |
| `.github/workflows/` | `ci.yml`：dotnet 分支推送和 PR 跑界面检查、测试；`release.yml`：推送 tag `tdprint-v{版本}` 时构建并发布 latest release |

错误日志：WebSocket 每个错误回复、界面命令每次失败、界面未处理的 JS 错误（`web/src/error-log.ts` → `log_frontend_error`）、WPF / 后台线程未处理异常都写进 TdPrint.log。

### 打印协议（已完成）

| 文件 | 内容 |
| --- | --- |
| `src/TdPrint.Core/Protocol/` | 任务字段、格式、校验规则、错误码、状态名，与旧版 `protocol.rs` 一致（校验失败的英文 message 也保持原样） |
| `src/TdPrint.Core/Jobs/PrintQueue.cs` | 内存 FIFO 队列；job_id / batch_id 本次运行内不能重复；批次整批进或整批拒 |
| `src/TdPrint.Core/Jobs/PrintWorker.cs` | 后台逐个处理：queued → downloading → printing → submitted / failed。Windows 拿不到打印队列结果，停在 submitted（旧版相同）。失败原因是中文 |
| `src/TdPrint.Core/Jobs/FileDownloader.cs` | http(s) 下载和 PDF data URL，大小上限、超时与旧版相同 |
| `src/TdPrint.Core/Documents/ImagePdf.cs` | PNG / JPEG 转一页 PDF（等比居中，透明合成白底），不依赖第三方库 |
| `src/TdPrint.Core/Jobs/TaskRecorder.cs`、`TaskHistoryStore.cs` | 内存日志（最近 500 条）+ SQLite 任务历史，继续用 `%APPDATA%\com.td.printbridge\task_history.sqlite3`，表结构不变，旧记录还在 |
| `src/TdPrint.Core/Server/AgentServer.cs` | 每个连接只推送自己提交的任务；「已接收」回复一定先于该任务的状态推送；本机 HTML 地址必须与发起页同源（旧版 `html_local_origin`） |

与旧版的小差别：
- 失败消息改成中文并写清处理办法（如「找不到打印机「X」，请确认…」），状态和错误码不变。
- `get_printers_list` / `get_printer_info` 的失败也按错误码返回（找不到打印机为 PRINTER_NOT_FOUND）。
- Office / HTML 任务不再先下载文件，直接失败。
- 状态检测面板对非 PASS 项显示后端给出的详情（中文），`printing.default_paper` 失败时能直接看到驱动现有纸张。

### 骨架阶段已写的部分

| 文件 | 内容 |
| --- | --- |
| `src/TdPrint.Core/Config/` | `AgentConfig`：字段与旧版一一对应，snake_case，能读旧版 config.json。`ConfigStore`：读写 `%APPDATA%\com.td.printbridge\config.json`，原子写入，保存时校验端口、Origin 和 IP |
| `src/TdPrint.Core/Security/AccessPolicy.cs` | IP 白名单（回环地址放行、支持 CIDR）、Origin 精确匹配、内置网站白名单、固定令牌（查询参数 `token` 或 `Bearer`；令牌正确且 Origin 为空或指向本机时跳过白名单），规则与旧版相同 |
| `src/TdPrint.Core/Printing/WindowsPrintBackend.cs` | 打印机列表用 EnumPrintersW level 5 加 GetDefaultPrinterW。**纸张直接取驱动 DeviceCapabilities 报告的列表**，包含"新建标签"建的纸，用来修上面那个问题。PDF 交给 SumatraPDF（`paperkind=驱动纸型编号`）；RAW 直接发给打印后台（spooler） |
| `src/TdPrint.Core/Printing/PaperMatcher.cs` | 按宽高匹配驱动纸型，容差 0.5 mm，方向必须一致。找不到时报错并列出驱动现有的全部纸张 |
| `src/TdPrint.Core/Printing/CalibrationPdf.cs` | 手写的最小 PDF 校准页（边框、十字线、尺寸文字），不依赖第三方库 |
| `src/TdPrint.Core/Printing/PrintService.cs` | 所有打印串行执行；测试打印 |
| `src/TdPrint.Core/Server/AgentServer.cs` | Kestrel 监听 `0.0.0.0:<端口>/ws`，做 IP、Origin 和令牌校验 |
| `src/TdPrint.Core/AgentRuntime.cs` | 组装各模块并注册界面命令；状态检测 `run_doctor` |
| `src/TdPrint.Core/Logging/FileLogger.cs` | `%LOCALAPPDATA%\com.td.printbridge\logs\TdPrint.log`，单文件 1 MB，保留 3 个归档 |
| `src/TdPrint.App/` | WPF 外壳：单实例（第二次启动时激活已有窗口）、托盘（打开、测试打印、退出）、关闭窗口时隐藏到托盘、`--autostart` 启动时只进托盘、注册表 Run 项实现开机自启、WebView2 加载界面、`WebBridge` 消息桥 |
| `tests/TdPrint.Core.Tests/` | 读旧配置、往返保存、端口校验；IP、Origin、令牌规则；纸张解码与匹配、Sumatra 参数、校准 PDF；WebSocket 消息 |
| `third_party/SumatraPDF.exe` | 从旧仓库 `apps/desktop/src-tauri/resources/windows/` 复制 |

**状态检测新增 `printing.default_printer`、`printing.default_paper`**：用和真正打印时完全相同的匹配逻辑检查默认纸张。旧版那种"检测通过、测试打印却报 paper not found"的情况，在状态检测里就能看出来。文案在 `web/src/i18n.ts`。

`Directory.Build.props` 打开了 `TreatWarningsAsErrors`。修警告，不要关掉这个开关。

### 界面（`web/`）

从旧仓库 `apps/desktop` 搬来，`web/src/shims/` 把 `@tauri-apps/*` 换成 WebView2 消息通道（`vite.config.ts` 和 `tsconfig.json` 里都配了别名），`api.ts` 只做了少量 TdPrint 定制。`App.vue` 在 0.3.1 重新设计：左侧导航（`navItems`）+ 分组设置（`components/SettingSection.vue`、`SettingRow.vue`），隐藏页仍按 `TDPRINT_SHOW_*` 开关出现在侧栏；`window-fit.ts` 的 `minHeight` 保证窗口放得下侧栏。首次使用引导（driver.js）已去掉。Vite 8 + Vitest 5。`vite.config.ts` 给 vitest 加了 `--no-experimental-webstorage`：Node 25 起自带的 `localStorage` 会盖住 jsdom 的。

## 环境准备（Windows）

```powershell
winget install Microsoft.DotNet.SDK.10
winget install OpenJS.NodeJS.LTS   # 已装可跳过
npm i -g pnpm
# WebView2 运行时 Win10/11 一般自带；没有的话 winget install Microsoft.EdgeWebView2Runtime
```

推荐用 Visual Studio 2026 或 Rider 打开 `TdPrint.slnx`，或者 VS Code 装 C# Dev Kit。


## 下一步（按顺序）

第 1 步（编译和单测）、第 2 步（搬界面）、第 4 步（WebSocket 打印协议）已完成，见上文。

### 3. 到现场 LABEL 那台机器验证纸张问题

这是重写最直接的收益，越早验证越好。可以先用 `dotnet publish` 出一个可执行文件拷过去：
- 设置页选 LABEL 并刷新，纸张下拉里应该出现驱动里"新建标签"建的纸，比如 76mm x 130mm。
- 状态检测里的 `printing.default_paper` 应该是 PASS。
- 点测试打印，校准页的边框应该刚好落在标签内。

如果列表里有这张纸但打出来尺寸不对（驱动不认 `paperkind`），就要在 `WindowsPrintBackend` 里补 DocumentProperties 校验：把 dmPaperSize 设为纸型编号，再用 CreateIC 读物理尺寸核对。旧仓库 `crates/runtime/src/printing/windows.rs` 的 `read_validated_papers` 可以参考。

再加一项：**真机打一张 PDF 和一张 PNG**（ERP 下发或用 `ws` 客户端发 data URL），确认份数、纸张、方向都对。

### 5. 管理功能

| 命令 | 状态 | 旧版参考 |
| --- | --- | --- |
| `get_config` / `save_config` / `list_printers` / `list_papers` / `print_test` / `run_doctor` | 已实现 | |
| `app_version` / `is_debug_build` / `open_url` / `relaunch` / `dialog_open` / `dialog_save` | 已实现（App 层） | |
| `get_task_history` / `get_task_history_events` / `get_logs` / `clear_task_history` | 已实现 | |
| `export_config_file` / `preview_config_import` / `import_config_file` | 未实现，按钮已隐藏 | `crates/cli/src/config_transfer.rs`：加密格式必须兼容，旧版导出的文件要能导入 |
| `tdprint_export_diagnostics` / `tdprint_upload_diagnostics` / `log_frontend_error` | 已实现 | 格式沿用 `apps/desktop/src-tauri/src/tdprint.rs`，新增系统信息、打印机、状态检测 |
| `update_check` / `update_download` | 已实现 | 替代 Tauri 更新器，见上文 |
| `test_remote_connection`、CLI 集成 | 不移植 | TdPrint 隐藏了远程任务和命令行工具（`TDPRINT_SHOW_*` 开关） |

未注册的命令会返回 `unsupported` 错误，界面上能看到是哪个命令没实现。

### 6. 安装、更新、发版

- 0.3.1 起有安装器（Velopack）：桌面和开始菜单快捷方式、「设置 → 应用」里的卸载项、增量更新，全程不需要管理员权限。便携版 zip 继续提供。
- **发版**：改 `Directory.Build.props` 的 Version，在 `docs/releases/{版本}.md` 写发版说明，提交到 `dotnet` 分支后推送 tag `tdprint-v{版本}`，CI 发布为 latest（文件清单见 `release.yml` 开头的注释）。
- **ERP 链接**：`https://github.com/bcdws/print-bridge/releases/latest/download/TdPrint_x64-setup.exe`，从 0.3.1 起重新可用（是 Velopack 安装器的副本）。0.3.0 那一版没有这个文件。
- packId 用 `TdPrintApp` 而不是 `TdPrint`：旧版 Tauri 装在 `%LOCALAPPDATA%\TdPrint`，同名会和旧版的文件、卸载程序互相干扰。
- **老客户端迁移**：旧版通过 Tauri 更新器读 `latest.json`，校验 minisign 签名后运行安装包。可以发最后一个 Tauri 版本，让它的更新指向新安装包（用旧仓库 Secret `TAURI_SIGNING_PRIVATE_KEY` 签名），新安装包负责卸载旧版，并保留 `%APPDATA%\com.td.printbridge`。**这一步上线前必须在测试机上完整演练。**
- 令牌通过仓库 Secret `TDPRINT_AUTH_TOKEN`、`TDPRINT_LOG_UPLOAD_TOKEN` 注入（csproj 读取这两个环境变量），发版时缺少令牌直接失败。
- 版本号从 0.3.0 开始（`Directory.Build.props`），比旧版 0.2.x 大。

## 要保持兼容的约定

- 配置目录：`%APPDATA%\com.td.printbridge\config.json`（Tauri identifier `com.td.printbridge`）；日志目录：`%LOCALAPPDATA%\com.td.printbridge\logs\`。
- 默认端口 17890，监听 0.0.0.0。`service.host` 字段只是为了兼容，固定写 127.0.0.1。
- 内置网站白名单：`https://oms.tongdacdsc.com`、`https://pt.kuasuda.com`，界面上隐藏，删不掉。
- 固定令牌：`ws://<ip>:17890/ws?token=<令牌>` 或 `Authorization: Bearer`。令牌值只存在 GitHub Secret 里。
- Office 打印禁用；远程任务、CLI、GitHub 跳转都不显示。

## 旧仓库的状态

- `main` 停在 v0.2.11 发版提交。报错显示修复已经发布：报错能看到具体原因。
- 补读驱动纸型的 Rust 修复写了一半，没验证，存放在 `git stash`（`stash@{0}`："wip: Windows 驱动自报纸型补读…"）。如果新版上线前需要先给 LABEL 机器出一个旧版补丁，可以 `git stash pop` 接着做，编译检查用 `cargo xwin clippy`。
