# PDFDesk

**PDFDesk** is a free, open-source, privacy-first cross-platform desktop PDF viewer and editor built with **C# (.NET 9)** and **Avalonia UI**.

Designed as a fast, modern, watermark-free alternative to proprietary PDF suites like Adobe Acrobat Pro, PDFDesk performs **100% of its processing locally** on your machine—zero cloud uploads, zero telemetry, and zero paywalls.

---

## Features

- **Fast Native Viewing:** Multi-document tabs, Continuous / Single / Two-Page Spread layouts, virtualized LRU page caching for 500+ page documents, Fit-to-Width / Fit-to-Page, Zoom slider & `Ctrl + Scroll`, **Middle-Mouse Hold-and-Drag Auto-Scroll**, Dark/Light UI themes, Invert Page Colors reading mode, clickable Thumbnails, hierarchical Outline/Bookmarks, and Full-Text Search (`Ctrl+F`) with live canvas highlights.
- **Page Management, Export & Printing:** Drag-and-drop thumbnail reordering, Rotate (`90° CW`, `90° CCW`, `180°`), Insert Blank Page, Delete Page, Merge PDFs, Split/Extract page ranges (`1-3, 5, 8-10`), Save (`Ctrl+S`) / Save As (`Ctrl+Shift+S`) with zero watermarks, Export PNG/JPG, and native OS Printing (`Ctrl+P`).
- **Annotations, Content Insertion & Undo/Redo:** Hardware-accelerated SkiaSharp canvas for Highlight, Underline, Strikethrough, Freehand Ink, Rectangles, Ellipses, Lines, Arrows, Sticky Notes (with Comments sidebar), Text Boxes, Stamps (`APPROVED`, `CONFIDENTIAL`, `DRAFT`, `REVIEWED`), Image Insertion, Headers/Footers/Page Numbers/Watermarks, Right Inspector Panel, and full Undo/Redo (`Ctrl+Z` / `Ctrl+Y`).
- **Interactive Forms & E-Signatures:** AcroForm detection & live interactive filling (text, multiline, checkboxes, radio buttons, dropdowns) with optional Flatten-on-Save, plus a 3-mode E-Signature Creator (**Draw**, **Type-to-Script**, **Upload PNG**) with local reusable Signature Library.
- **Pro Editing & Offline OCR:** Direct PDFium object inspection & manipulation (move, scale, rotate, delete, in-place text block replacement with `TextBlockClusterer` & font fallback), plus offline **Tesseract OCR** embedding invisible searchable text layers and Edit Scanned Text mode.
- **Privacy, Security & Optimization:** **True Redaction** (permanently strips underlying text/objects before painting black redaction bars), one-click **Metadata Scrubber**, **PDF File Optimization**, and **AES-256 Encryption** (via `qpdf`).

---

## Tech Stack & Architecture

| Layer | Project | Responsibility |
| :--- | :--- | :--- |
| **Core** | `src/PDFDesk.Core` | Pure C# domain models, Undo/Redo `CommandHistory`, `CoordinateMapper`, `LruCache`, `PageRangeParser`, `TextBlockClusterer`, and engine interfaces (**zero UI or native dependencies** — WASM-ready). |
| **Engines** | `src/PDFDesk.Engines` | Async native interop wrappers for **PDFium** (`PDFiumCore`), **qpdf**, and **Tesseract OCR**. |
| **Desktop UI** | `src/PDFDesk.Desktop` | Cross-platform **Avalonia UI** app (MVVM via `CommunityToolkit.Mvvm` + DI) with **SkiaSharp** interactive canvas overlays. |
| **Tests** | `tests/PDFDesk.Tests` | Unit, integration, round-trip persistence, redaction, OCR, and 50-PDF benchmark tests. |

---

## Documentation

- [Product Requirements Document (PRD)](./docs/pdfdesk_product_requirements_document.md)
- [Development Phases & Roadmap (Phases 1–8)](./docs/development_phases.md)

---

## Getting Started

### Prerequisites
- [.NET 9 SDK](https://dotnet.microsoft.com/download)
- Optional: [Tesseract OCR](https://github.com/tesseract-ocr/tesseract) (for offline OCR) and [qpdf](https://qpdf.sourceforge.io/) (for AES-256 encryption & linearization)

### Build, Test & Run
```bash
dotnet restore PDFDesk.sln
dotnet build PDFDesk.sln
dotnet test PDFDesk.sln
dotnet run --project src/PDFDesk.Desktop
```

---

## License

MIT License — see [LICENSE](./LICENSE). All bundled third-party dependencies use permissive licenses (MIT, Apache-2.0, BSD).
