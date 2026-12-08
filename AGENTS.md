# AGENTS.md

TdPrint：Windows 本地打印助手。.NET 10 重写旧版 Tauri/Rust 项目（`bcdws/print-bridge`），**只移植现有功能**，协议、配置、界面保持兼容。进度和待办见 `docs/handoff.md`，开工前先读；协议见 `docs/protocol.md`，改协议时同步更新。

## 结构

- `src/TdPrint.Core`（net10.0）：配置、访问控制、打印、命令分发、WebSocket 服务。纯逻辑可在任何平台单测；调用 Win32 的类型标 `[SupportedOSPlatform("windows")]`。
- `src/TdPrint.App`（net10.0-windows，WPF）：窗口、托盘、单实例、开机自启、WebView2 桥接。不放业务逻辑。
- `tests/TdPrint.Core.Tests`（xUnit）。
- `web/`：Vue 3 界面（从旧仓库 `apps/desktop` 搬来），`pnpm build` 输出到 `src/TdPrint.App/wwwroot`。
- `third_party/SumatraPDF.exe`：PDF 打印，随程序发布。

## 命令

```powershell
dotnet build TdPrint.slnx
dotnet test
dotnet run --project src/TdPrint.App

# 界面热更新：先起 Vite，再让 App 加载开发地址
pnpm --dir web dev
$env:TDPRINT_DEV_URL = "http://localhost:1420"; dotnet run --project src/TdPrint.App
```

## 规则

- 兼容优先：WebSocket 协议、`%APPDATA%\com.td.printbridge\config.json` 的字段（snake_case）、界面命令名都沿用旧版，ERP / PDA / 老用户配置不用改。
- 界面命令：前端 `invoke('<命令名>', args)` → `WebBridge` → `CommandRouter`。参数名是 JS 的 camelCase，返回值 snake_case，错误为 `{ kind, message }`；命令名与旧版 Tauri 一致。
- 管理功能只走 WebView2 消息通道，不在网络端口上暴露。
- 内置网站白名单两处同步：`AccessPolicyRules.BuiltinOrigins` 和 `web/src/tdprint.ts` 的 `TDPRINT_BUILTIN_ORIGINS`。
- 固定访问令牌由构建环境变量 `TDPRINT_AUTH_TOKEN` 注入，日志上传令牌由 `TDPRINT_LOG_UPLOAD_TOKEN` 注入，**永远不要提交令牌值**。发版：改 `Directory.Build.props` 版本、写 `docs/releases/{版本}.md`，推送 tag `tdprint-v{版本}`，由 `.github/workflows/release.yml` 发布。
- 日志只在仓库人员点「上传日志」时上传，不要加自动上传。
- 报错信息直接显示给仓库人员：写清原因和处理办法（中文）。
- 提交信息：Conventional Commits，中文描述。
