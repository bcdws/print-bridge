# TdPrint

Windows 本地打印助手：ERP / PDA 页面通过 `ws://<打印电脑IP>:17890/ws` 提交打印任务，本程序调用本机打印机打印。

由 [bcdws/print-bridge](https://github.com/bcdws/print-bridge)（Tauri + Rust，fork 自 vergil-lai/print-bridge）用 .NET 10 重写，协议、配置文件和界面保持兼容。

- 开发交接与进度：[docs/handoff.md](docs/handoff.md)
- WebSocket 协议（调用方参考）：[docs/protocol.md](docs/protocol.md)
- 协作约定：[AGENTS.md](AGENTS.md)

许可证 Apache-2.0（见 [LICENSE](LICENSE)），随包的 SumatraPDF 适用其自身许可证（见 [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md)）。
