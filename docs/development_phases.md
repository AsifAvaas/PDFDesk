# PDFDesk — Development Phases & Roadmap

This document breaks the entire **PDFDesk** project (defined in [pdfdesk_product_requirements_document.md](./pdfdesk_product_requirements_document.md)) into **8 achievable, self-contained phases**. Each phase has a clear **Starting Point**, **Objective**, concrete **Tasks & Deliverables**, and a verifiable **Target (Definition of Done)** so you can build, test, and commit the project incrementally without getting overwhelmed.

---

## Overview

| Phase | Name | Focus | Milestone Alignment |
| :---: | :--- | :--- | :--- |
| **1** | Environment Setup & Solution Scaffolding | Toolchain, solution structure, MVVM/DI, native dependencies | Foundation |
| **2** | Minimal Viable Prototype (Basic Viewer) | PDFium rendering, coordinate math, single-PDF prototype | v0.1 Alpha (Start) |
| **3** | Complete Desktop Viewer & Workspace UI | Tabs, virtualization, sidebar, search, dark/invert mode | v0.1 Alpha (Complete) |
| **4** | Page Management, Export & Printing | `qpdf` integration, reorder/merge/split, save, export, print | v0.5 Beta (Part 1) |
| **5** | Annotations, Content Insertion & Undo/Redo | SkiaSharp overlay, markup tools, stamps, command stack | v0.5 Beta (Part 2) |
| **6** | Interactive Forms & E-Signatures | AcroForm filling, draw/type/upload signatures | v1.0 Public Launch |
| **7** | Pro Editing & OCR | Direct PDFium object/text editing, font fallback, Tesseract OCR | v1.5 Pro Editing |
| **8** | Security, Optimization, Testing & Release | True redaction, AES-256, metadata scrubber, QA & installers | v2.0 Privacy & Release |

---

## Phase 1: Environment Setup & Solution Scaffolding

### Starting Point
An empty repository containing only the documentation (`README.md` and `docs/`), with `.NET 9 SDK` and `Git` installed on the development machine.

### Objective
Install the required development stacks, set up the decoupled multi-project .NET solution architecture (`Core`, `Engines`, `Desktop`, `Tests`), configure MVVM and Dependency Injection, and verify that an empty Avalonia desktop shell compiles and launches cleanly.

### Key Tasks & Deliverables
1. **Version Control & Repo Hygiene:**
   - Initialize Git repository (if not already initialized) with a `.NET`/Avalonia `.gitignore`, `LICENSE` (MIT or Apache-2.0), and `.editorconfig`.
2. **Solution & Project Creation (`PDFDesk.sln`):**
   - `src/PDFDesk.Core` — Pure C# class library (zero UI dependencies) for domain models, interfaces (`IPdfRenderer`, `IPdfEditor`, `IOcrEngine`), and command-pattern contracts.
   - `src/PDFDesk.Engines` — Class library referencing `PDFDesk.Core` for native interop wrappers (PDFium, qpdf, Tesseract).
   - `src/PDFDesk.Desktop` — Avalonia UI desktop application referencing `PDFDesk.Core` and `PDFDesk.Engines`.
   - `tests/PDFDesk.Tests` — xUnit test project referencing `PDFDesk.Core` and `PDFDesk.Engines`.
3. **Core NuGet Packages & DI Setup:**
   - Add `Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`, `Avalonia.Skia`, `CommunityToolkit.Mvvm`, and `Microsoft.Extensions.DependencyInjection`.
   - Configure the Avalonia `App.axaml.cs` composition root with DI and a starter `MainWindow` + `MainWindowViewModel`.
4. **Native Dependency Strategy:**
   - Select and install permissive (MIT/Apache-2.0/BSD) PDFium bindings (e.g., `PDFiumCore` or custom P/Invoke wrapper) and verify native binaries resolve on Windows (`win-x64`).

### Clear Target (Definition of Done)
- `dotnet build` succeeds with zero errors across all four projects.
- `dotnet test` runs and passes a baseline smoke test.
- `dotnet run --project src/PDFDesk.Desktop` opens an empty, themed Avalonia desktop window with a title bar and placeholder layout.
- Architectural boundary holds: `PDFDesk.Core` has zero references to Avalonia or native engine packages.

---

## Phase 2: Minimal Viable Prototype (Basic PDF Viewer)

### Starting Point
The scaffolded solution from Phase 1 builds and launches an empty Avalonia window.

### Objective
Build a small, working end-to-end prototype that opens a local PDF file, renders its pages via PDFium on a background thread, and displays them smoothly with basic zoom and scrolling.

### Key Tasks & Deliverables
1. **Coordinate System Foundation (`PDFDesk.Core`):**
   - Implement `CoordinateMapper` to convert between PDF space (bottom-left origin, 72 DPI points) and UI canvas space (top-left origin, DIPs + zoom factor).
   - Write comprehensive unit tests covering rotations (0°, 90°, 180°, 270°), DPI scaling, and zoom levels.
2. **PDFium Rendering Engine (`PDFDesk.Engines`):**
   - Implement `PdfiumDocument` and `PdfiumRenderer` behind `IPdfRenderer`.
   - Support opening a document, reading page count and page dimensions, and asynchronously rendering a page to a bitmap/Skia image using `Task.Run` with `CancellationToken`.
3. **Prototype Viewer UI (`PDFDesk.Desktop`):**
   - Add a simple **Open File** button (`Ctrl+O`) using Avalonia's native `StorageProvider`.
   - Display rendered pages inside a scrollable viewport with basic zoom controls (`+`, `-`, `Ctrl + Scroll`).
   - Show basic status info (file name, current page / total pages, zoom percentage).

### Clear Target (Definition of Done)
- You can launch PDFDesk, pick any standard local PDF file, and view all of its pages clearly.
- Zooming in/out re-renders sharp text without freezing the UI thread.
- `CoordinateMapper` unit tests pass 100%.

---

## Phase 3: Complete Desktop Viewer & Workspace UI

### Starting Point
A working single-document PDF prototype from Phase 2 that renders pages and supports basic zoom/scroll.

### Objective
Transform the prototype into a fast, polished, daily-driver PDF reader with the full desktop workspace layout, virtualized rendering for large documents, multi-document tabs, navigation sidebars, search, and theming.

### Key Tasks & Deliverables
1. **Workspace Layout & Ribbon Shell:**
   - Implement the full UI chrome: Top Menu & Ribbon Toolbar (`Home`, `Annotate`, `Edit`, `Pages`, `Protect`), Document Tab Bar, Left Collapsible Sidebar, Center Viewport, Right Collapsible Inspector Panel, and Bottom Status Bar.
2. **Multi-Document & View Modes:**
   - Open multiple PDFs simultaneously in tabs with independent scroll/zoom state.
   - Support **Continuous Scroll**, **Single Page**, and **Two-Page Spread** layouts, plus **Fit-to-Width** and **Fit-to-Page** zoom presets.
3. **Virtualized High-Performance Rendering:**
   - Implement viewport virtualization so only visible pages plus a small buffer are rendered and cached in memory (LRU bitmap cache).
4. **Sidebar & Full-Text Search:**
   - **Thumbnails Panel:** Async low-DPI page previews with click-to-jump.
   - **Outline/Bookmarks Panel:** Hierarchical document bookmark tree via PDFium.
   - **Full-Text Search (`Ctrl+F`):** Search text across pages, highlight matches on the canvas, and step through next/previous results.
5. **Theming & Keyboard Shortcuts:**
   - Light/Dark UI theme toggle + optional **"Invert Page Colors"** reading mode.
   - Standard keyboard navigation (`Ctrl+O`, `Ctrl+W`, `Ctrl+F`, `Ctrl+Plus/Minus`, arrow/PageUp/PageDown).

### Clear Target (Definition of Done)
- A 500+ page PDF opens in `<200ms` for the first visible page, scrolls smoothly, and stays under **300MB RAM** thanks to virtualization.
- Multiple PDFs can be opened in tabs, searched via `Ctrl+F`, navigated via thumbnails/bookmarks, and viewed in Dark + Invert mode.
- **Milestone reached:** `v0.1 — Alpha` (complete read-only viewer).

---

## Phase 4: Page Management, Export & Printing (`qpdf` Integration)

### Starting Point
A complete, fast read-only PDF viewer (`v0.1 Alpha`) from Phase 3.

### Objective
Integrate `qpdf` for lossless structural PDF manipulation so users can organize pages, merge/split documents, save watermark-free files, export pages to images, and print natively.

### Key Tasks & Deliverables
1. **`qpdf` Interop Layer (`PDFDesk.Engines`):**
   - Wrap `qpdf` behind a clean structural editing interface in `PDFDesk.Core` (handling background execution, progress reporting, and cancellation).
2. **Page Organizer Actions:**
   - Drag-and-drop page reordering in the Thumbnail sidebar (and/or dedicated Page Grid view).
   - Rotate selected pages (90° CW, 90° CCW, 180°), delete pages, and insert blank pages.
   - **Merge PDFs:** Combine multiple PDF files into one document.
   - **Split / Extract:** Extract a page range (e.g., `1-3, 5, 8-10`) into a new PDF file.
3. **Save, Export & Printing:**
   - Implement **Save** and **Save As** with dirty-state tracking (`*` indicator on unsaved tabs and close confirmation) and zero watermarks.
   - Export selected or all pages as **PNG** or **JPG** at configurable DPI.
   - Integrate native OS print dialog support.

### Clear Target (Definition of Done)
- Users can reorder, rotate, delete, insert, merge, and split pages, save the result to a new PDF, and open it cleanly in Chrome, Edge, or Adobe Reader with zero watermarks or corruption.
- Pages export cleanly to PNG/JPG and print via the OS print dialog.
- Automated tests verify round-trip page count, rotation, and merge/split outputs.

---

## Phase 5: Annotations, Content Insertion & Undo/Redo

### Starting Point
A viewer and page organizer from Phase 4 capable of lossless saving and structural edits.

### Objective
Build the interactive SkiaSharp overlay canvas, full Undo/Redo command architecture, markup tools, content insertion (text, images, stamps, headers/footers), and contextual property inspector.

### Key Tasks & Deliverables
1. **Command Pattern Undo/Redo (`PDFDesk.Core`):**
   - Implement `ICommandAction` and `CommandHistory` supporting `Ctrl+Z` / `Ctrl+Y` across annotations, content insertions, and page actions.
2. **Interactive SkiaSharp Canvas Overlay (`PDFDesk.Desktop`):**
   - Render live selection handles, bounding boxes, and vector strokes smoothly over the PDF page using `CoordinateMapper`.
   - Wire up the **Right Inspector Panel** to dynamically display properties (color, opacity, stroke width, font, size, alignment) for the selected tool or object.
3. **Markup Tools:**
   - Text selection + **Highlight**, **Underline**, and **Strikethrough** annotations.
   - **Freehand Pen/Ink** drawing with customizable color and thickness.
   - **Vector Shapes:** Rectangles, ellipses, lines, and arrows.
   - **Sticky Notes / Comments:** Place notes on pages and manage them in a consolidated Sidebar Comments Panel.
4. **Content Insertion & Persistence:**
   - Insert **Text Boxes**, **Images** (PNG/JPG/SVG), and **Custom Stamps** (`APPROVED`, `CONFIDENTIAL`, etc.).
   - Add **Headers, Footers, Page Numbers**, and custom text/image watermarks.
   - Persist annotations and inserted content back into the PDF file format on Save so they remain standard and viewable in other PDF readers.

### Clear Target (Definition of Done)
- All markup tools and content insertions work smoothly on the canvas, can be modified via the Inspector, and support full Undo/Redo.
- Saved PDFs preserve annotations and inserted objects accurately when reopened in PDFDesk and third-party PDF viewers.
- **Milestone reached:** `v0.5 — Beta` (usable daily-driver PDF editor).

---

## Phase 6: Interactive Forms & E-Signatures

### Starting Point
A full viewer, page organizer, and annotation editor (`v0.5 Beta`) from Phase 5.

### Objective
Enable users to fill out standard AcroForm PDFs and create, save, and apply handwritten or typed e-signatures, completing the `v1.0` feature set.

### Key Tasks & Deliverables
1. **AcroForm Detection & Interaction:**
   - Detect interactive AcroForm fields via PDFium (text fields, multiline text, checkboxes, radio button groups, dropdowns/combo boxes).
   - Render interactive overlays or bind directly to PDFium form-fill callbacks so users can tab through fields, type values, and toggle selections.
   - Persist filled form data (with optional "Flatten Form" export).
2. **E-Signature Workflow:**
   - Build a **Signature Creator Modal** supporting three input modes:
     1. **Draw** with mouse/stylus (smooth ink curve).
     2. **Type-to-Script** using bundled open-source cursive fonts.
     3. **Upload** a transparent PNG signature image.
   - Save created signatures locally in the user's app data directory for quick reuse.
   - Drag, resize, and place signatures onto any page (integrated with Undo/Redo).

### Clear Target (Definition of Done)
- Standard tax/contract AcroForm PDFs can be filled, saved, reopened, and read accurately in Adobe Reader and Chrome.
- Users can create, save, reuse, and place signatures on documents cleanly.
- **Milestone reached:** `v1.0 — Public Launch` feature completeness.

---

## Phase 7: Pro Editing & OCR (PDFium Object Editing + Tesseract)

### Starting Point
A complete `v1.0` PDF workspace with viewing, organizing, annotations, forms, and signatures from Phase 6.

### Objective
Deliver Adobe Acrobat Pro–style direct PDF content editing (manipulating existing text, images, and vectors in place) and offline Tesseract OCR for scanned documents.

### Key Tasks & Deliverables
1. **Direct Object Manipulation (PDFium):**
   - Inspect and select existing page objects (images, paths/vectors, text objects) with hit-testing via `CoordinateMapper`.
   - Move, resize, rotate, replace, or delete existing images and vector graphics directly in the PDF object tree.
2. **In-Place Text & Smart Text-Block Editing:**
   - Implement a spatial-clustering heuristic in `PDFDesk.Core` to group fragmented PDF text runs (by baseline Y, font style, and horizontal gap) into editable multi-line text blocks with basic word wrap.
   - **Subsetted Font Fallback:** Detect missing glyphs when editing existing text; automatically fall back to metric-compatible open-source fonts (e.g., Liberation / Noto) and embed the required subset on save.
3. **Tesseract OCR Engine (`PDFDesk.Engines`):**
   - Integrate Tesseract OCR behind `IOcrEngine` running asynchronously with progress and cancellation.
   - Generate an invisible searchable text layer over scanned/image-only pages.
   - Implement optional **"Edit Scanned Text"** mode: detect bounding boxes, mask/inpaint the background color, and overlay editable text.

### Clear Target (Definition of Done)
- Users can fix typos, edit dates/numbers, and move or replace embedded images inside existing PDFs without corrupting layout.
- Running OCR on a scanned image-only PDF produces a searchable PDF where text can be found via `Ctrl+F` and copied/highlighted.
- **Milestone reached:** `v1.5 — Pro Editing`.

---

## Phase 8: Security, Optimization, Full Testing & Release Packaging

### Starting Point
A feature-complete PDF editing and OCR suite (`v1.5`) from Phase 7.

### Objective
Implement privacy/security features (true redaction, encryption, metadata scrubbing, compression), run comprehensive end-to-end QA and performance benchmarking, and package cross-platform installers for public release.

### Key Tasks & Deliverables
1. **Privacy & Security Features:**
   - **True Redaction:** Permanently remove underlying text characters, vector paths, and clipped image regions beneath redaction marks (verified by confirming text cannot be searched or extracted afterward).
   - **Encryption & Permissions (via `qpdf`):** Add/remove AES-256 user/owner passwords and configure print/copy/edit permissions.
   - **Metadata Scrubber:** One-click removal of author, producer, creator, timestamps, XMP metadata, and hidden document properties.
2. **File Optimization:**
   - Compress/downsample embedded images and strip unused PDF objects to reduce file size.
3. **Comprehensive Testing & Benchmarking:**
   - Assemble a **50-PDF benchmark suite** (scanned, encrypted, multi-column, CJK/subsetted fonts, large 500+ page docs, CAD/vector-heavy files) and verify **zero crashes**.
   - Profile and verify NFR targets:
     - Cold startup `< 1.5s`
     - Initial page render `< 200ms`
     - Typical memory usage `< 300MB`
   - Run round-trip compatibility checks in Adobe Reader, Chrome, and macOS Preview.
   - Audit all third-party licenses to confirm strict permissive compliance (MIT, Apache-2.0, BSD — zero AGPL).
4. **Release Packaging & CI/CD (and WASM Readiness Check):**
   - Set up GitHub Actions CI/CD to build, test, and package installers for Windows (`.msi`/`.exe`), macOS (`.dmg`), and Linux (`.AppImage`/Flatpak).
   - Verify `PDFDesk.Core` remains 100% platform-agnostic and ready for future Avalonia WebAssembly (`v2.0`) expansion.

### Clear Target (Definition of Done)
- Redacted content is permanently unrecoverable via text extraction or PDF inspection tools.
- All unit, integration, and 50-PDF benchmark tests pass with zero crashes and all performance/memory targets met.
- Automated CI produces working, installable release binaries for target desktop platforms.
- **Milestone reached:** `v2.0 — Production Release`.
