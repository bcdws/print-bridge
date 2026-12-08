# Third-Party Notices

This project includes or may distribute third-party components under their own
licenses.

## SumatraPDF

PrintBridge includes the Windows portable SumatraPDF executable for PDF
printing:

```text
src-tauri/resources/windows/SumatraPDF.exe
```

- Project: SumatraPDF
- Website: https://www.sumatrapdfreader.org/
- Source code: https://github.com/sumatrapdfreader/sumatrapdf
- License: GNU General Public License version 3
- Bundled version: 3.6.1 64-bit portable
- ZIP SHA-256: `98b33a518d42986856d225064b0cd2d3643ecf78cbf84ab873d26cc51877a544`
- EXE SHA-256: `719f689b34f47be8ca105ce8484948474dafde0e106bab599e4a89326070c3d0`

SumatraPDF is not covered by this project's Apache License 2.0. Its own license
terms apply when redistributing binaries that include it.

## PDFsharp

TdPrint uses PDFsharp to compose label pages with footer text (SKU / location):

- Project: PDFsharp
- Website: https://www.pdfsharp.com/
- Source code: https://github.com/empira/PDFsharp
- License: MIT
- Bundled version: 6.2.4 (NuGet package `PDFsharp`)

PDFsharp 6.5 and later are licensed under AGPL-3.0 with a runtime license check;
TdPrint stays on 6.2.4, the last MIT-licensed release.

## PDFium

TdPrint uses PDFium to render the first page of a label and detect the blank
margins to trim before adding footer text:

- Project: PDFium (prebuilt binaries by pdfium-binaries)
- Website: https://pdfium.googlesource.com/pdfium/
- Binaries: https://github.com/bblanchon/pdfium-binaries
- License: Apache License 2.0 (NuGet license expression `Apache-2.0`)
- Bundled version: 160.0.8165 (NuGet package `bblanchon.PDFium.Win32`, `pdfium.dll`)
