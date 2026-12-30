# Product Requirements Document (PRD): PDFDesk

**Product Name:** PDFDesk  
**Version:** 1.0 (Draft)  
**License:** Open Source (MIT or Apache-2.0 recommended)  
**Platform:** Cross-Platform Desktop (Windows, macOS, Linux) — *Web App (WASM) in Future Phase*  
**Core Stack:** C# (.NET), Avalonia UI, PDFium, qpdf, Tesseract OCR  

---

## 1. Executive Summary

**PDFDesk** is a free, open-source, privacy-first desktop PDF editor built on **C# (.NET)**. It provides a fast, modern, and watermark-free alternative to expensive proprietary software like Adobe Acrobat Pro. Designed with a clean desktop-first workspace, PDFDesk empowers users to view, organize, annotate, sign, redact, and directly edit existing PDF content locally on their machines—without uploading sensitive documents to cloud servers.

---

## 2. Vision, Goals & Non-Goals

### Vision
To become the go-to open-source desktop PDF workspace that combines native performance, an intuitive UI, and true in-place document editing with zero watermarks or paywalls.

### Primary Goals
* **100% Local & Private:** All file processing happens offline on the user's machine. Zero telemetry, zero cloud uploads.
* **Zero Watermarks:** Full export and editing capabilities using permissively licensed open-source engines.
* **Native Performance:** Smooth 60 FPS scrolling, zooming, and object manipulation even on large (500+ page) documents.
* **Future-Proof Architecture:** Decouple the core PDF engine from the UI so the application can eventually expand to a browser-based WebAssembly (WASM) version.

### Non-Goals (For v1.0)
* Cloud storage, real-time multiplayer collaboration, or user accounts.
* Full desktop publishing (DTP) or Word-processor-style document creation from scratch (e.g., replacing Microsoft Word or Adobe InDesign).
* Proprietary DRM or Adobe LiveCycle (XFA) dynamic form support.

---

## 3. Target Audience & User Personas

| Persona | Profile | Core Pain Point | Key PDFDesk Features |
| :--- | :--- | :--- | :--- |
| **Everyday Professional** | Freelancer, office worker, or small business owner. | Needs to sign contracts, fill forms, fix typos in invoices, and merge PDFs without paying $20/month. | Page organizer, form filling, e-signatures, in-place text editing. |
| **Student & Researcher** | University student or academic. | Reads heavy textbooks/papers; needs fast highlighting, notes, and dark mode without sluggish apps. | Fast rendering, dark/invert mode, sticky notes, OCR for scanned readings. |
| **Privacy-Conscious User** | Legal, healthcare, finance, or open-source advocate. | Refuses to upload confidential documents to free online PDF tools due to data-leak risks. | 100% offline processing, true redaction, metadata scrubbing, encryption. |

---

## 4. Tech Stack & High-Level Architecture

PDFDesk uses a **modular, decoupled architecture** written primarily in **C# (.NET 8/9)**, interoperating with specialized native C/C++ engines for heavy PDF lifting.

### 4.1 Technology Stack
* **Core UI Framework:** **Avalonia UI** (C# / XAML) — Cross-platform (Windows, macOS, Linux), Skia-backed 2D rendering, and official WebAssembly support for the future web app.
* **Architecture Pattern:** **MVVM** (Model-View-ViewModel) using `CommunityToolkit.Mvvm` and Dependency Injection.
* **PDF Rendering & Object Editing:** **PDFium** (Apache-2.0 / BSD) via C# bindings (e.g., `PDFiumCore` or custom P/Invoke wrapper). Handles page rendering and direct manipulation of text, image, and vector objects.
* **Structural Manipulation & Security:** **qpdf** (Apache-2.0) — Handles lossless merging, splitting, linearization, compression, and AES-256 encryption/decryption.
* **OCR Engine:** **Tesseract OCR** (Apache-2.0) — Converts scanned/image-only PDFs into searchable and editable text.
* **Interactive Canvas Overlay:** **SkiaSharp** (integrated with Avalonia) for rendering smooth selection boxes, freehand drawings, and vector annotations over the PDF page.

### 4.2 Architectural Layers
1. **`PDFDesk.Core` (Class Library):** Pure C# domain models, command pattern (Undo/Redo stack), coordinate-mapping math, and abstract interfaces (`IPdfRenderer`, `IPdfEditor`, `IOcrEngine`). *Zero UI dependencies.*
2. **`PDFDesk.Engines` (Native Interop Layer):** Concrete implementations wrapping PDFium, qpdf, and Tesseract. Runs heavy tasks on background threads (`Task.Run`) to keep the UI responsive.
3. **`PDFDesk.Desktop` (Avalonia UI App):** Views, ViewModels, custom Skia canvas controls, keyboard shortcuts, and OS file-system integration.

---

## 5. Functional Requirements (Phased Roadmap)

### Phase 1: MVP — Fast Viewer & Page Organizer
* **Document Viewing:**
  * Open single or multiple PDFs in a tabbed interface.
  * Smooth continuous scroll, single-page, and two-page spread modes.
  * Zoom controls (fit-to-width, fit-to-page, percentage, `Ctrl + Scroll`).
  * Dark Mode UI + optional "Invert Page Colors" reading mode.
  * Collapsible sidebar with page thumbnails and document outline (bookmarks).
  * Full-text search (`Ctrl + F`) with match highlighting and navigation.
* **Page Management:**
  * Drag-and-drop page reordering via thumbnail view.
  * Rotate pages (90° CW/CCW, 180°), delete pages, and insert blank pages.
  * Merge multiple PDFs into one; split/extract page ranges into a new PDF.
* **Export & Printing:**
  * Save / Save As (zero watermarks).
  * Export individual or all pages as PNG/JPG images.
  * Native OS print dialog support.

### Phase 2: Annotations, Forms & Signing
* **Markup Tools:**
  * Highlight, underline, and strikethrough selectable text.
  * Freehand pen/ink drawing with customizable color and stroke thickness.
  * Vector shapes (rectangles, ellipses, lines, arrows).
  * Sticky notes / text comments with a consolidated comments panel.
* **Content Insertion:**
  * Insert new text boxes with font, size, color, and alignment controls.
  * Insert images (PNG/JPG/SVG) and custom stamps (e.g., "APPROVED", "CONFIDENTIAL").
  * Add headers, footers, page numbers, and custom text/image watermarks.
* **Forms & Signatures:**
  * Fill out standard AcroForm fields (text inputs, checkboxes, radio buttons, dropdowns).
  * Create, save, and place handwritten signatures (draw with mouse/stylus, type-to-script, or upload transparent PNG).
* **Editing Workflow:**
  * Full Undo/Redo stack (`Ctrl + Z` / `Ctrl + Y`) across all annotations and page actions.

### Phase 3: Pro Editing (Adobe Acrobat Pro–Style)
* **Direct Object Manipulation (via PDFium):**
  * Select, move, resize, rotate, replace, or delete existing images and vector graphics inside a PDF.
  * Select and edit existing text objects in place (fixing typos, changing dates/numbers, deleting lines).
* **Smart Text-Block Editing:**
  * Heuristic grouping of adjacent PDF text fragments into editable multi-line text blocks with basic word wrap.
  * Automatic font-fallback and font embedding when a user types characters missing from a subsetted PDF font.
* **OCR-to-Editable:**
  * Run Tesseract OCR on scanned pages to generate an invisible searchable text layer.
  * Optional "Edit Scanned Text" mode: detect text bounding boxes, mask/inpaint the background, and replace with editable text.

### Phase 4: Security, Optimization & Web Expansion
* **True Redaction:** Permanently strip underlying text, vector, and image data from selected regions (not merely covering them with a black rectangle).
* **Security & Privacy:**
  * Add/remove password protection (AES-256 encryption) and set permissions (print/copy restrictions).
  * One-click metadata scrubber (removes author, creation tool, timestamps, and hidden properties).
* **File Optimization:** Compress embedded images and strip unused PDF objects to reduce file size.
* **Web App (Future):** Compile `PDFDesk.Core` + Avalonia UI + PDFium to WebAssembly (WASM) for a zero-install browser version.

---

## 6. Non-Functional Requirements

* **Performance:**
  * Cold startup time under **1.5 seconds**.
  * Initial page render under **200ms** for standard documents.
  * Virtualized page rendering (only render visible pages + a small buffer) to keep RAM usage under **300MB** for typical documents.
* **Cross-Platform Compatibility:**
  * Windows 10/11 (x64, ARM64), macOS 13+ (Apple Silicon & Intel), Linux (Ubuntu/Fedora AppImage & Flatpak).
* **Licensing & Compliance:**
  * All bundled third-party dependencies must use permissive licenses (MIT, Apache-2.0, BSD) to keep PDFDesk cleanly open-source without AGPL conflicts.
* **Accessibility:**
  * Full keyboard navigation for core actions and standard desktop shortcuts (`Ctrl/Cmd + O, S, P, Z, Y, F`).

---

## 7. Core Engineering Challenges & Mitigations

| Challenge | Description | Mitigation Strategy |
| :--- | :--- | :--- |
| **Coordinate System Mismatch** | PDFs use a bottom-left origin in points (72 DPI), while UI canvases use a top-left origin in device-independent pixels (DIPs). | Centralize all conversions in a dedicated `CoordinateMapper` service in `PDFDesk.Core`, rigorously covered by unit tests. |
| **Subsetted Fonts** | Many PDFs only embed the glyphs actually used on the page, causing missing characters when editing. | Detect missing glyphs on edit; automatically fall back to the closest metric-compatible open-source font (e.g., Liberation/Noto fonts) and embed the subset on save. |
| **Paragraph Reflow** | PDFs store fragmented text runs rather than paragraphs. | Implement a spatial-clustering heuristic (grouping by baseline Y-position, font style, and horizontal gap) to reconstruct editable text blocks. |
| **UI Freezing on Heavy Ops** | OCR, merging 100MB files, or rendering high-DPI pages can block the UI thread. | Execute all PDFium, qpdf, and Tesseract calls asynchronously on background worker threads with cancellation tokens and progress indicators. |

---

## 8. UI/UX Layout & Workspace Design

PDFDesk follows a clean, familiar desktop workspace inspired by modern productivity tools:

* **Top Menu & Ribbon Toolbar:** Contextual tabs (`Home`, `Annotate`, `Edit`, `Pages`, `Protect`) with crisp vector icons and tooltips.
* **Document Tab Bar:** Switch between multiple open PDFs cleanly.
* **Left Collapsible Sidebar:** Toggle between **Page Thumbnails**, **Outline/Bookmarks**, and **Annotations List**.
* **Center Interactive Viewport:** High-DPI PDF canvas with smooth pan/zoom and floating contextual toolbars when text or objects are selected.
* **Right Collapsible Inspector Panel:** Context-sensitive properties (e.g., font/color controls when editing text, stroke width when drawing, or page dimensions).
* **Bottom Status Bar:** Page counter (`Page 3 of 24`), zoom slider, view-mode toggles, and background task progress indicator.

---

## 9. Success Metrics (KPIs)

* **Product Performance:** Zero crashes across a benchmark suite of 50 diverse PDFs (scanned, encrypted, multi-column, large CAD/vector files).
* **Open-Source Adoption (6 Months Post-Launch):**
  * 500+ GitHub Stars and active community issue/PR engagement.
  * Clean CI/CD automated builds producing installers for Windows (`.msi`/`.exe`), macOS (`.dmg`), and Linux (`.AppImage`).
* **User Satisfaction:** Verified 100% watermark-free output and accurate round-trip saving across Adobe Reader, Chrome, and Preview.

---

## 10. High-Level Release Plan

| Milestone | Target Scope | Deliverable |
| :--- | :--- | :--- |
| **v0.1 — Alpha** | Avalonia shell + PDFium viewer + zoom/scroll/thumbnails. | Working read-only cross-platform viewer. |
| **v0.5 — Beta** | Page organizer (merge, split, rotate, reorder) + basic annotations + save. | Usable daily-driver PDF tool. |
| **v1.0 — Public Launch** | Forms, signatures, undo/redo, polish, installers, and documentation. | First stable open-source release on GitHub. |
| **v1.5 — Pro Editing** | Direct object manipulation, in-place text editing, and Tesseract OCR. | Full Acrobat Pro–style editing suite. |
| **v2.0 — Privacy & Web** | True redaction, encryption, metadata scrubber, and WASM web prototype. | Complete desktop + web ecosystem. |