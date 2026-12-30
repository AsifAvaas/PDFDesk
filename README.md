# PDFDesk

**PDFDesk** is a free, open-source, privacy-first cross-platform desktop PDF viewer and editor built with **C# (.NET)** and **Avalonia UI**.

Designed as a fast, modern, watermark-free alternative to proprietary PDF suites like Adobe Acrobat Pro, PDFDesk performs **100% of its processing locally** on your machine—zero cloud uploads, zero telemetry, and zero paywalls.

---

## Key Features (Planned)

- **Fast Native Viewing:** Smooth 60 FPS scrolling, tabbed interface, continuous/single/two-page layouts, virtualized rendering for 500+ page documents, Dark Mode, Invert Page Colors, thumbnails, bookmarks, and full-text search (`Ctrl+F`).
- **Page Organization:** Drag-and-drop page reordering, rotation, deletion, blank page insertion, lossless merge/split, image export (PNG/JPG), and native printing.
- **Annotations & Markup:** Highlight, underline, strikethrough, freehand ink, vector shapes, sticky notes, text boxes, images, stamps, headers/footers, and full Undo/Redo (`Ctrl+Z` / `Ctrl+Y`).
- **Forms & E-Signatures:** Standard AcroForm filling and reusable signatures (draw, type-to-script, or upload PNG).
- **Pro Editing & OCR:** Direct manipulation of existing PDF text, images, and vectors with automatic font fallback, plus offline Tesseract OCR for scanned PDFs.
- **Privacy & Security:** True content redaction, AES-256 password encryption, one-click metadata scrubbing, and file size optimization.

---

## Tech Stack & Architecture

PDFDesk uses a modular, decoupled architecture to maintain native desktop performance while staying ready for future WebAssembly (WASM) expansion:

| Layer | Project | Responsibility |
| :--- | :--- | :--- |
| **Core** | `PDFDesk.Core` | Pure C# domain models, Undo/Redo command stack, `CoordinateMapper`, and engine interfaces (zero UI dependencies). |
| **Engines** | `PDFDesk.Engines` | Async native interop wrappers for **PDFium** (rendering & object editing), **qpdf** (merge/split/encryption), and **Tesseract OCR**. |
| **Desktop UI** | `PDFDesk.Desktop` | Cross-platform **Avalonia UI** app (MVVM via `CommunityToolkit.Mvvm`) with **SkiaSharp** interactive canvas overlays. |
| **Tests** | `PDFDesk.Tests` | Unit, integration, and round-trip PDF verification tests. |

---

## Documentation

- [Product Requirements Document (PRD)](./docs/pdfdesk_product_requirements_document.md) — Full vision, personas, functional/non-functional requirements, and engineering challenges.
- [Development Phases & Roadmap](./docs/development_phases.md) — Step-by-step 8-phase implementation guide with starting points, objectives, and completion criteria for each phase.

---

## Prerequisites

- [.NET 9 SDK](https://dotnet.microsoft.com/download) (or .NET 8+)
- Git
- Supported OS: Windows 10/11 (x64/ARM64), macOS 13+ (Apple Silicon/Intel), or Linux (x64)

---

## Getting Started

> **Status:** Planning & Documentation complete. Implementation begins at **Phase 1** in [docs/development_phases.md](./docs/development_phases.md).

Once the solution is scaffolded in Phase 1, you will be able to build and run PDFDesk with:

```bash
dotnet restore
dotnet build
dotnet test
dotnet run --project src/PDFDesk.Desktop
```

---

## License

Open Source — MIT or Apache-2.0 (all bundled third-party engines use permissive MIT, Apache-2.0, or BSD licenses).
