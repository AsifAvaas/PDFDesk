<div align="center">

<img src="./docs/assets/banner.png" alt="PDFDesk — Fast. Offline. Watermark-Free Desktop PDF Studio" width="100%" />

<br /><br />

# PDFDesk

**A fast, 100% offline, watermark-free desktop PDF viewer & editor — built as a modern open-source alternative to Adobe Acrobat Pro.**

<p>
  <a href="https://github.com/AsifAvaas/PDFDesk/releases/latest">
    <img src="https://img.shields.io/github/v/release/AsifAvaas/PDFDesk?style=for-the-badge&color=CE2143&label=Download%20Latest" alt="Latest Release" />
  </a>
  <a href="https://github.com/AsifAvaas/PDFDesk/releases">
    <img src="https://img.shields.io/github/downloads/AsifAvaas/PDFDesk/total?style=for-the-badge&color=1473E6" alt="Total Downloads" />
  </a>
  <a href="https://github.com/AsifAvaas/PDFDesk/actions/workflows/ci.yml">
    <img src="https://img.shields.io/github/actions/workflow/status/AsifAvaas/PDFDesk/ci.yml?style=for-the-badge&label=CI%20%26%20Build" alt="CI Status" />
  </a>
  <a href="./LICENSE">
    <img src="https://img.shields.io/badge/License-MIT-16A34A?style=for-the-badge" alt="MIT License" />
  </a>
</p>

<p>
  <img src="https://img.shields.io/badge/.NET-9.0-512BD4?style=flat-square&logo=dotnet" alt=".NET 9" />
  <img src="https://img.shields.io/badge/Avalonia_UI-11.2-0D66D0?style=flat-square" alt="Avalonia UI" />
  <img src="https://img.shields.io/badge/Engine-PDFium_%2B_Skia-CE2143?style=flat-square" alt="PDFium + Skia" />
  <img src="https://img.shields.io/badge/Platforms-Windows_%7C_macOS_%7C_Linux-374151?style=flat-square" alt="Cross-Platform" />
</p>

[Download Now](#-download--install) • [Features](#-features) • [How to Use](#-how-to-use) • [Keyboard Shortcuts](#-keyboard-shortcuts) • [Build from Source](#-build-from-source)

</div>

---

## Why PDFDesk?

| Guarantee | What It Means |
| :--- | :--- |
| **100% Local & Private** | Every render, edit, merge, OCR scan, redaction, and print runs locally on your machine. **Zero cloud uploads, zero accounts, zero telemetry.** |
| **Zero Watermarks & Paywalls** | Edit existing PDF text, combine files, sign documents, redact sensitive data, and save cleanly — forever free under the MIT license. |
| **Native Speed** | Powered by bundled native **PDFium** + hardware-accelerated **Skia** rendering with virtualized LRU page caching for 500+ page documents. |

---

## 📥 Download & Install

Self-contained builds include the .NET runtime and PDFium — **no extra runtime installation required**.

| Platform | Package | How to Run |
| :--- | :--- | :--- |
| **Windows (x64)** | [`PDFDesk-win-x64.zip`](https://github.com/AsifAvaas/PDFDesk/releases/latest) | Unzip the archive and double-click **`PDFDesk.exe`** (also supports **Open with PDFDesk**) |
| **Ubuntu / Debian (x64)** | [`pdfdesk_amd64.deb`](https://github.com/AsifAvaas/PDFDesk/releases/latest) | Double-click or run `sudo apt install ./pdfdesk_*_amd64.deb` (adds App Launcher & **Open with PDFDesk**) |
| **Linux Portable (x64)** | [`PDFDesk-linux-x64.tar.gz`](https://github.com/AsifAvaas/PDFDesk/releases/latest) | Extract and run `./PDFDesk-linux-x64/PDFDesk` |
| **macOS (Apple Silicon)** | [`PDFDesk-osx-arm64.tar.gz`](https://github.com/AsifAvaas/PDFDesk/releases/latest) | Extract, run `xattr -cr PDFDesk-osx-arm64` once (unsigned app), then `./PDFDesk-osx-arm64/PDFDesk` |

> **Browse all releases & checksums:** [GitHub Releases →](https://github.com/AsifAvaas/PDFDesk/releases)

---

## ✨ Features

### 📄 Modern Studio Viewer
- **Multi-Tab Workspace** with Acrobat-style **Menu** dropdown, **Light & Dark Mode**, and **Invert Page Colors** reading mode
- **Continuous Scroll**, **Single Page**, and **Two-Page Spread** layouts
- **Middle-Mouse Hold & Drag Auto-Scroll** (60 FPS smooth scrolling)
- **Full-Text Search (`Ctrl+F`)** with live canvas match highlights, `Ctrl+A` / `Ctrl+C` text selection & copy
- Slide-out **Thumbnails**, **Bookmarks / Outline**, **Comments**, and **Inspector** panels

### ✏️ MS-Word–Style In-Place PDF Editing
- **Smart Paragraph vs. Standalone Line Detection:** Continuous prose paragraphs edit as unified reflowing blocks, while contact blocks, form fields, and tables stay cleanly separated
- **Native Single-Layout Rich-Text Editor:** Pixel-exact cursor & selection with live **Bold (`Ctrl+B`)**, **Italic (`Ctrl+I`)**, **Underline (`Ctrl+U`)**, **Text Color**, and **Font Family / Size** formatting on individual words or sentences
- **Text Alignment:** **Left**, **Center**, **Right**, and true glyph-measured **Justify** — live on screen and preserved on Save
- **Move, Resize, Rotate & Delete** existing text blocks and embedded images, with full **Undo / Redo (`Ctrl+Z` / `Ctrl+Y`)**

### 🗂️ Combine Files & Organize Pages
- Dedicated **Combine Files Studio:** Add PDFs incrementally, drag-and-drop cards to reorder, preview multi-page files, remove mistakes, and export a single merged PDF
- **Organize Pages Toolbar:** Rotate (`90° Left/Right/180°`), reorder up/down, insert blank pages, delete pages, extract custom page ranges (`1-3, 5, 8-10`), and export pages to **PNG / JPG**

### 🖍️ Annotations, Forms & E-Signatures
- Text-hugging **Highlight**, **Underline**, and **Strikethrough** with customizable color swatches
- **Freehand Pen** & **Eraser** (with custom cursor feedback), **Rectangles**, **Ellipses**, **Lines**, **Arrows**, **Sticky Notes** (hover preview + pastel card editor), **Text Boxes**, **Stamps** (`APPROVED`, `CONFIDENTIAL`, `DRAFT`, `REVIEWED`, plus custom), and **Image Insertion**
- **Interactive AcroForm Filling** (text fields, checkboxes, radio buttons, dropdowns) with optional **Flatten on Save**
- **3-Mode E-Signature Creator:** Draw freehand, Type-to-Script, or Upload PNG, saved in a local reusable Signature Library

### 🖨️ Native Printing, OCR & Security
- **Acrobat-Style Print Dialog (`Ctrl+P`):** Lists all installed Windows printers, copies, grayscale mode, page range, sizing (`Fit`, `Actual size`, `Shrink`, `Custom Scale %`), orientation, live preview, and direct **300-DPI native Windows GDI printing**
- **True Redaction:** Permanently strips underlying text & vector objects before painting black redaction bars
- **Metadata Scrubber:** One-click removal of `/Info` (Author, Title, Creator, Producer, Dates) & XMP metadata
- **Offline OCR & Encryption:** Supports optional **Tesseract OCR** (searchable text layer + edit scanned text) and optional **`qpdf`** (AES-256 encryption & Flate linearization)

---

## 🚀 How to Use

1. **Open a PDF:** Click **`+ Open`** (or press `Ctrl+O`), or drag & drop PDF files directly onto the window.
2. **Edit Existing PDF Text:**
   - Click **Edit** in the top bar (or **Edit a PDF** in the left `All tools` drawer).
   - Click directly inside any paragraph or line to edit it in place.
   - Highlight specific words and use **`B` / `I` / `U`**, **Color**, or **Align Left / Center / Right / Justify** in the left panel.
   - Click **`Done`** when finished, then **`Save` (`Ctrl+S`)** or **`Save As` (`Ctrl+Shift+S`)**.
3. **Combine Multiple PDFs:** Click **Combine files** in `All tools` (or `Menu → Combine files`), click **`+ Add files`**, drag cards into your desired order, preview any file, and click **Combine**.
4. **Annotate or Sign:** Use the floating quick-tool pill on the left of the canvas for Highlight, Sticky Note, Pen, Eraser, Text Box, Shapes, Stamps, or click **E-Sign** to place a signature.
5. **Print:** Click the **Print** icon (or press `Ctrl+P`), choose your printer, pages, grayscale, and scaling with live preview, and click **Print**.

---

## ⌨️ Keyboard Shortcuts

| Shortcut | Action |
| :--- | :--- |
| `Ctrl + O` | Open PDF file(s) |
| `Ctrl + S` / `Ctrl + Shift + S` | Save / Save As (watermark-free) |
| `Ctrl + P` | Open Print dialog |
| `Ctrl + F` | Find text in document (`F3` / `Shift+F3` for next/prev) |
| `Ctrl + Z` / `Ctrl + Y` | Undo / Redo |
| `Ctrl + B` / `I` / `U` | Bold / Italic / Underline selected text (in Edit mode) |
| `Ctrl + +` / `Ctrl + -` / `Ctrl + 0` | Zoom In / Zoom Out / Reset Zoom (`Ctrl + Scroll` also zooms) |
| `Middle-Click + Drag` | Smooth 60 FPS auto-scroll |
| `Ctrl + W` / `Ctrl + Q` | Close current tab / Exit application |

---

## 🧩 Optional Companion Tools

PDFDesk works 100% out of the box with **zero external installs**. Installing these optional free tools on your system `PATH` unlocks extra pro features automatically:

| Optional Tool | Unlocks |
| :--- | :--- |
| [Tesseract OCR](https://github.com/tesseract-ocr/tesseract) | Offline OCR (searchable text layer on scanned PDFs & Edit Scanned Text) |
| [qpdf](https://qpdf.sourceforge.io/) | AES-256 password encryption & deep Flate/object-stream PDF compression |

---

## 🏗️ Architecture & Build from Source

| Layer | Project | Responsibility |
| :--- | :--- | :--- |
| **Core** | [`src/PDFDesk.Core`](./src/PDFDesk.Core) | Pure C# domain models, Undo/Redo `CommandHistory`, `CoordinateMapper`, `LruCache`, `PageRangeParser`, `TextBlockClusterer`, and engine interfaces (zero UI or native deps). |
| **Engines** | [`src/PDFDesk.Engines`](./src/PDFDesk.Engines) | Native interop for **PDFium** (`PDFiumCore`), **Tesseract OCR**, and **qpdf**. |
| **Desktop UI** | [`src/PDFDesk.Desktop`](./src/PDFDesk.Desktop) | Cross-platform **Avalonia UI** desktop app (MVVM + DI + Skia + native GDI printing). |
| **Tests** | [`tests/PDFDesk.Tests`](./tests/PDFDesk.Tests) | 44 automated unit, persistence, clustering, redaction, OCR, and 50-PDF benchmark tests. |

### Build & Run Locally (requires [.NET 9 SDK](https://dotnet.microsoft.com/download))

```bash
git clone https://github.com/AsifAvaas/PDFDesk.git
cd PDFDesk
dotnet restore PDFDesk.sln
dotnet build PDFDesk.sln -c Release
dotnet test PDFDesk.sln -c Release
dotnet run --project src/PDFDesk.Desktop
```

### Publish a Self-Contained Portable Windows Build

```powershell
dotnet publish src/PDFDesk.Desktop/PDFDesk.Desktop.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=false -o dist/PDFDesk-win-x64
```

---

## 📚 Documentation & License

- [Product Requirements Document (PRD)](./docs/pdfdesk_product_requirements_document.md)
- [Development Roadmap (Phases 1–8)](./docs/development_phases.md)
- Licensed under the **[MIT License](./LICENSE)** — free for personal and commercial use.
