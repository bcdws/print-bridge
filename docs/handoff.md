# 交接文档

更新于 2026-12-08。

## 现状

TdPrint 是 Windows 本地打印助手，用 .NET 10 + WPF + WebView2 重写旧版 `bcdws/print-bridge`（Tauri 2 + Rust，最新发布版本 v0.2.11）。当前版本 0.3.1，已经基本可用：

- WebSocket 协议完整移植，ERP、PDA 不用改。协议说明见 [protocol.md](protocol.md)，调用方联动修改时以它为准。
- 界面：打印设置、任务记录、关于（检查更新）、状态检测、下载 / 上传诊断日志。
- 有安装器（Velopack）和便携版 zip，支持在线更新。
- `dotnet build` 0 警告，`dotnet test` 110 个全过；`web/` 的 `pnpm test`、`lint`、`typecheck`、`format:check` 全过。

重写的原因：一是 Rust 编译太慢；二是旧版读纸张时从系统表单（EnumFormsW）出发逐个校验，部分标签机驱动用"新建标签"建的纸全被过滤掉了，结果测试打印报 `paper not found`。新版直接取驱动报告的纸张列表（DeviceCapabilities）。

代码在 `bcdws/print-bridge` 的 `dotnet` 分支。它和 Tauri 版的 `main` 是两条独立历史，`main` 不要动。

## 刻意不做 / 与旧版的差别

- **Office（docx / xlsx / pptx）和 HTML（html / raw-html）打印**：协议照常接收和校验，任务以 failed 结束，原因里写明"请转换为 PDF 后打印"。以后要做 HTML，可以用 WebView2 的 `PrintToPdfAsync`。
- **不移植**：远程任务、命令行工具、配置导出 / 导入、关于页的 GitHub 链接。相关界面代码已经删掉。`config.json` 里的 `remote` 字段保留，原样读写，保证旧配置不丢。
- **白名单页默认隐藏**（`web/src/tdprint.ts` 的 `TDPRINT_SHOW_WHITELISTS`）：业务域名已内置，PDA 走令牌。配置文件里已有的白名单照常生效，把开关改成 true 就能在界面里编辑。
- 失败消息改成中文，并写清处理办法。状态名和错误码不变。
- `get_printers_list` / `get_printer_info` 的失败也按错误码返回，比如找不到打印机返回 `PRINTER_NOT_FOUND`。
- 状态检测新增 `printing.default_printer`、`printing.default_paper`。它们和真正打印时用同一套纸张匹配逻辑，"检测通过但打印报 paper not found"的情况在这里就能看出来。

## 代码地图

| 位置 | 内容 |
| --- | --- |
| `src/TdPrint.Core/Server/AgentServer.cs` | Kestrel 监听 `0.0.0.0:<端口>/ws`，做 IP / Origin / 令牌校验和消息分发 |
| `src/TdPrint.Core/Protocol/` | 任务字段、格式、校验规则、错误码、状态名（与旧版 `protocol.rs` 一致） |
| `src/TdPrint.Core/Jobs/` | `PrintQueue` 内存 FIFO 队列；`PrintWorker` 逐个处理，状态依次是 queued → downloading → printing → submitted / failed；`FileDownloader` 负责下载；`TaskRecorder` 统一出口，写日志、写历史、推送 WebSocket；`TaskHistoryStore` 是 SQLite 任务历史 |
| `src/TdPrint.Core/Documents/ImagePdf.cs` | PNG / JPEG 包成一页 PDF（等比居中，透明部分合成白底），不依赖第三方库 |
| `src/TdPrint.Core/Printing/` | `WindowsPrintBackend`：用 EnumPrintersW 列打印机，用 DeviceCapabilities 取纸张，PDF 交给 SumatraPDF（`paperkind=驱动纸型编号`），RAW 直接发给打印后台（spooler）。`PaperMatcher`：按宽高匹配，误差 0.5 mm，方向必须一致。`CalibrationPdf`：校准页。`PrintService`：所有打印串行执行 |
| `src/TdPrint.Core/Security/AccessPolicy.cs` | IP 白名单（支持 CIDR）、Origin 白名单、内置白名单、固定令牌 |
| `src/TdPrint.Core/Config/` | `AgentConfig` 的字段与旧版一一对应（snake_case）；`ConfigStore` 原子写入，保存时做校验 |
| `src/TdPrint.Core/AgentRuntime.cs` | 组装各模块，注册界面命令，实现状态检测 `RunDoctor` |
| `src/TdPrint.Core/Diagnostics/` | 诊断日志（不含凭据）和「上传日志」（写到私有仓库 `bcdws/tdprint-logs`，只在手动点击时上传） |
| `src/TdPrint.Core/Updates/`、`src/TdPrint.App/VelopackUpdater.cs`、`UpdateApplier.cs` | 安装版用 Velopack 更新；便携版用 `GitHubUpdater` 下载 zip，校验 SHA-256，重启时由脚本覆盖文件 |
| `src/TdPrint.App/` | WPF 外壳：单实例、托盘、关闭窗口时隐藏到托盘、`--autostart`、注册表开机自启、WebView2 加载界面；`WebBridge` 是界面命令通道 |
| `web/src/bridge.ts` | 前端唯一的后端通道。`api.ts` / `updater.ts` / `tdprint.ts` 在它上面封装命令 |
| `web/src/App.vue` | 整个界面：左侧导航加分组设置（`SettingSection` / `SettingRow`）；`window-fit.ts` 让窗口高度跟随内容 |
| `scripts/publish.ps1`、`.github/workflows/` | 打包（便携版 zip 加 Velopack 安装器）；`ci.yml` 跑检查，`release.yml` 在推送 tag 时发版 |
| `third_party/SumatraPDF.exe` | PDF 打印，随程序发布 |

界面命令：前端 `invoke('<命令名>', args)` → `WebBridge` → `CommandRouter`。没注册的命令返回 `unsupported` 错误。

错误日志写在 `%LOCALAPPDATA%\com.td.printbridge\logs\TdPrint.log`（单个文件 1 MB，保留 3 个归档），包括 WebSocket 错误回复、界面命令失败、前端未处理的 JS 错误、未处理的异常。

## 要保持兼容的约定

- 配置：`%APPDATA%\com.td.printbridge\config.json`；任务历史：同目录下的 `task_history.sqlite3`，表结构不变。
- 默认端口 17890，监听 0.0.0.0。`service.host` 字段只为兼容保留，固定写 127.0.0.1。
- 内置网站白名单两处同步维护：`AccessPolicyRules.BuiltinOrigins` 和 `web/src/tdprint.ts` 的 `TDPRINT_BUILTIN_ORIGINS`。
- 令牌通过仓库 Secret `TDPRINT_AUTH_TOKEN`、`TDPRINT_LOG_UPLOAD_TOKEN` 注入（csproj 读环境变量），发版时缺少令牌直接失败。不要提交令牌值。
- 安装器的 packId 用 `TdPrintApp`：旧版 Tauri 装在 `%LOCALAPPDATA%\TdPrint`，用同一个名字会和旧版的文件、卸载程序互相干扰。
- `Directory.Build.props` 打开了 `TreatWarningsAsErrors`。遇到警告就修，不要关掉这个开关。

## 发版

1. 改 `Directory.Build.props` 的 Version。
2. 写 `docs/releases/{版本}.md`。
3. 提交到 `dotnet` 分支，推送 tag `tdprint-v{版本}`，CI 会发布为 latest（文件清单见 `release.yml` 开头的注释）。

ERP 里的下载链接 `https://github.com/bcdws/print-bridge/releases/latest/download/TdPrint_x64-setup.exe` 指向 Velopack 安装器的副本，从 0.3.1 起可用。

## 待办

1. **现场验证**（做完后从这里删掉）：
   - 在 LABEL 标签机上，纸张下拉里能看到"新建标签"建的纸，状态检测的 `printing.default_paper` 是 PASS，校准页的边框刚好落在标签内。
   - 真机打印一张 PDF 和一张 PNG，确认份数、纸张、方向都对。
   - 如果列表里有这张纸，但打出来尺寸不对（驱动不认 `paperkind`），就在 `WindowsPrintBackend` 里补 DocumentProperties 校验：把 dmPaperSize 设成纸型编号，再用 CreateIC 读出物理尺寸核对。可以参考旧仓库 `crates/runtime/src/printing/windows.rs` 的 `read_validated_papers`。
2. **老客户端迁移**：旧版通过 Tauri 更新器读 `latest.json`，校验 minisign 签名后运行安装包。可以发最后一个 Tauri 版本，让它的更新指向新安装包（签名用旧仓库的 Secret `TAURI_SIGNING_PRIVATE_KEY`）。新安装包负责卸载旧版，并保留 `%APPDATA%\com.td.printbridge`。**上线前必须在测试机上完整演练。**
3. **调用方联动**：要扩展协议的话，按 [protocol.md](protocol.md) 最后一节的规则做。

## 环境

```powershell
winget install Microsoft.DotNet.SDK.10
winget install OpenJS.NodeJS.LTS
npm i -g pnpm
# WebView2 运行时 Win10/11 一般自带；没有的话 winget install Microsoft.EdgeWebView2Runtime
```

常用命令见 [AGENTS.md](../AGENTS.md)。

## 旧仓库

`bcdws/print-bridge` 的 `main` 停在 v0.2.11。补读驱动纸型的 Rust 修复写了一半，没有验证，存在旧仓库的 `git stash`（"wip: Windows 驱动自报纸型补读…"）。只有在新版上线前需要先给 LABEL 机器出一个旧版补丁时才用得上。
