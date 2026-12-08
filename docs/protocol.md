# WebSocket 协议（调用方参考）

ERP 页面和 PDA 通过 WebSocket 给 TdPrint 发打印任务。协议与旧版 print-bridge 完全一致，旧调用方不用改。实现在 `src/TdPrint.Core/Server/AgentServer.cs`、`src/TdPrint.Core/Protocol/`。

## 连接

- 地址：`ws://<打印电脑IP>:17890/ws`（端口可在界面改，默认 17890，监听 0.0.0.0）。
- 访问控制要同时通过两项检查，没通过的在握手阶段直接返回 HTTP 403：
  - **IP**：回环地址始终放行；其他地址要在 `security.allowed_ips` 里（单个 IP 或 CIDR），带正确令牌时不检查。
  - **Origin**：要精确匹配内置白名单（`https://oms.tongdacdsc.com`、`https://pt.kuasuda.com`）或 `security.allowed_origins`。带正确令牌、并且 Origin 为空或指向本机时不检查。
- 令牌（PDA 用）：查询参数 `?token=<令牌>` 或请求头 `Authorization: Bearer <令牌>`。令牌值只存在 GitHub Secret 里，构建时注入。
- 所有消息都是 JSON 文本帧，字段用 snake_case。

## 请求

| type | 字段 | 回复 |
| --- | --- | --- |
| `ping` | `time`（整数） | `{ type: "pong", time, agent_status: "ready", version, features }` |
| `get_printers_list` | `request_id` | `{ type: "printers_list", request_id, printers: [...] }` |
| `get_printer_info` | `request_id`, `printer_name` | `{ type: "printer_info", request_id, printer: { ..., papers, trays: [], media_types: [] } }` |
| `get_print_queue` | `request_id` | `{ type: "print_queue", request_id, jobs: [{ request_id, batch_id, job_id, status: "queued", message }] }` |
| `print` | `request_id` + 一个任务的字段（平铺在同一层） | 先推送 `queued`，之后推送状态 |
| `print_batch` | `request_id`, `batch_id`, `jobs: [任务...]` | 整批接收或整批拒绝；接收时推送一条 `job_id = batch_id` 的 `queued` |

`pong` 的 `version` 是 TdPrint 版本，`features` 是本版支持的可选功能（目前只有 `footer`）；0.4.0 之前的版本没有这两个字段。

打印机对象：`name, is_default, dpi, port, is_local, is_network, is_virtual`。界面里设置了默认打印机时，`is_default` 表示 TdPrint 的默认打印机，不是 Windows 的。纸张对象：`id, name, width_mm, height_mm`，来自驱动报告的纸张列表。

## 任务字段

| 字段 | 说明 |
| --- | --- |
| `job_id` | 必填，本次运行内不能重复（`JOB_DUPLICATED`）；`batch_id` 同理（`BATCH_DUPLICATED`） |
| `format` | 必填：`pdf` / `image` / `png` / `jpg` / `jpeg` / `raw`；`docx` / `xlsx` / `pptx` / `html` / `raw-html` 能通过校验，但任务直接以 failed 结束 |
| `file_url` | 文件任务必填：http(s) 地址，或 `data:application/pdf;base64,...` |
| `data_base64` | 只用于 `raw`：原样发给打印机（ZPL / TSPL 等），不接受 `file_url`、`paper`、`copies` |
| `printer_name` | 可选，默认用界面设置的默认打印机 |
| `paper` | 可选 `{ width_mm, height_mm }`，默认用界面设置的纸张；必须能在驱动纸张里匹配到（误差 0.5 mm，方向一致） |
| `copies` | 可选，默认 1，范围 1 到 `limits.max_copies`（默认 100） |
| `footer` | 可选，面单附加信息，只用于文件任务，见下文「面单附加信息」 |

文件按内容识别格式，必须与 `format` 一致：`pdf` 只接受 PDF，`image` 接受 PNG 和 JPEG，`png`、`jpg`/`jpeg` 只接受对应格式，否则任务失败。PDF 交给 SumatraPDF 原样打印。图片会先包成一页 PDF，页面等于纸张尺寸，图片等比缩放后居中，透明部分合成白底。

限制（`config.json` 的 `limits`）：文件 20 MB，批量 20 个，下载超时 30 秒。

## 推送

```json
{ "type": "job_status", "request_id": "...", "job_id": "...", "status": "queued", "message": "queued" }
```

状态按这个顺序推送：`queued` → `downloading` → `printing` → `submitted` 或 `failed`。`submitted` 表示已提交到 Windows 打印队列，之后打印机是否真正出纸拿不到，所以不会推送 `completed`（旧版也一样）。`failed` 的 `message` 是中文，写了原因和处理办法，可以直接显示给仓库人员。

每个连接只收到自己提交的任务的推送。「已接收」回复一定先于该任务的状态推送。

## 错误

```json
{ "type": "error", "request_id": "...", "error_code": "PRINTER_NOT_FOUND", "message": "..." }
```

错误码：`ORIGIN_NOT_ALLOWED`, `INVALID_MESSAGE`, `PRINTER_NOT_CONFIGURED`, `PRINTER_NOT_FOUND`, `PAPER_NOT_CONFIGURED`, `PAPER_NOT_FOUND`, `DOWNLOAD_FAILED`, `FILE_TOO_LARGE`, `UNSUPPORTED_FORMAT`, `FORMAT_MISMATCH`, `OFFICE_CONVERT_FAILED`, `PRINT_FAILED`, `JOB_DUPLICATED`, `BATCH_DUPLICATED`, `BATCH_TOO_LARGE`, `COPIES_OUT_OF_RANGE`, `SERVICE_PORT_IN_USE`, `INTERNAL_ERROR`。

消息格式错误时（`INVALID_MESSAGE`），`message` 保留旧版的英文原文。任务开始执行以后才出现的问题（找不到打印机、下载失败等）不走 `error`，而是推送 `failed` 状态。

## 面单附加信息 `footer`

用途：面单预打印时在面单下方附上 SKU、数量、库位等文字，一张面单仍然只打一页。内容由调用方决定，TdPrint 只负责排版。

```json
{
  "type": "print",
  "request_id": "...",
  "job_id": "...",
  "format": "pdf",
  "file_url": "https://.../label.pdf",
  "footer": {
    "rows": [["SKU-A * 2", "A-01-03*2"], ["SKU-B * 1", "B-02-11*1"]],
    "font_size_pt": 10
  }
}
```

| 字段 | 说明 |
| --- | --- |
| `footer.title` | 可选，单行文字，最多 100 个字符 |
| `footer.columns` | 可选，表头，1 到 4 列；不传就不画表头 |
| `footer.rows` | 可选，表格行，最多 50 行；每行的格数与 `columns` 一致（不传 `columns` 时 1 到 4 格），每格最多 64 个字符 |
| `footer.font_size_pt` | 可选，文字大小（pt），6 到 24，默认 8；行高为字号的 1.3 倍 |

- `title` 和 `rows` 至少要有一个非空。
- 只用于文件任务（`pdf` / `image` / `png` / `jpg` / `jpeg`）；其他格式带 `footer`，或字段不符合上面的限制，在接收时返回 `INVALID_MESSAGE`。
- 文字用 Windows 自带的微软雅黑（没有时依次用宋体、黑体、Arial），中文、英文都能显示；泰文等其他文字不保证。

排版（`src/TdPrint.Core/Documents/LabelComposer.cs`）：

1. 新建一页 PDF，页面等于这次打印用的纸张（`paper` 或界面设置的默认纸张），四周留 2 mm 边距。
2. 裁掉面单四周的空白：用 PDFium 以 100 dpi 渲染面单第一页，找出有内容的区域（外扩 3 pt），只保留这一块。很多面单（TikTok、SPX 等）页面比实际内容高，底部是大片空白，裁掉后附加信息才能紧跟在实际面单下面。页面带旋转、整页空白或 PDFium 不可用时不裁，按整页处理。
3. 文字按 `font_size_pt`（默认 8 pt）；多列时列宽按各列最长文字分配，放不下按比例压缩，超长的格子以「…」截断。
4. 信息区（含与面单之间 3 mm 的间距）最高为页面高度的 35%；放不下的行省略，最后一行显示「… +N」（N 为省略的行数）。字号越大，能放的行数越少。
5. 裁剪后的面单等比缩放到信息区以外的区域，水平居中、贴顶；信息区在面单下方，中间隔 3 mm。
6. 多页 PDF 只在第一页加附加信息，其余页原样追加，打印时照常缩放到纸张。图片面单先转成同尺寸的一页 PDF 再合成。

合成后的第一页与纸张尺寸完全一致，所以一张面单不会因为附加信息多打一页。面单 PDF 无法读取（加密、损坏）时推送 `failed` 状态，`message` 写明原因。

旧版 TdPrint 会忽略不认识的字段：带了 `footer` 也只会打印没有附加信息的面单，并且不报错。所以调用方必须先 `ping`，确认 `pong.features` 包含 `footer` 再发送；没有时提示仓库人员升级 TdPrint，或者明确改为不带附加信息打印。

## 改协议之前

调用方（ERP、PDA）和老用户都依赖这份协议。新增字段要做成可选的，并且保持向后兼容。不要改已有字段的名字、类型和含义，也不要改状态和错误码。改了以后同步更新本文件，在 `docs/releases/{版本}.md` 里写明变化。
