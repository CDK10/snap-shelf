# Development

## Requirements

- Windows 10 1809+ / 11, 64-bit
- .NET 8 SDK
- (optional, for Thai OCR) Tesseract: `winget install UB-Mannheim.TesseractOCR`

## Build / run

```powershell
dotnet build SnapShelf.sln -c Release
dotnet run --project src/SnapShelf
```

Only one copy runs at a time (a second launch just opens the History window of the running one),
so exit the installed SnapShelf from its tray icon before `dotnet run`.

## Install on this machine

```powershell
./scripts/deploy-local.ps1                 # → C:\Tools\SnapShelf, keeps SnapShelf.old.exe, restarts it
./scripts/deploy-local.ps1 -Target D:\Apps\SnapShelf
```

This is a framework-dependent build (needs the .NET 8 Desktop Runtime). It starts the app through
`explorer.exe`, so it does not close when the terminal / IDE that launched it closes.

## Project layout

```text
.github/
  workflows/ci.yml          build on every push / pull request
  workflows/release.yml     tag v* → self-contained zip → GitHub release
  release-template.md       release notes ({{VERSION}}, {{SHA256}} filled in)
docs/                       this guide, releasing.md
scripts/
  deploy-local.ps1          build + install + restart on this machine
  package-release.ps1       build the release zip (exe + tessdata + README) into artifacts/
src/SnapShelf/
  Program.cs                entry point; --edit <img> and --ocr <img> command-line modes
  AppCore.cs                tray icon + menu, global hotkeys, clipboard watcher, auto-delete timer
  Core.cs                   Settings (settings.json), Store (captures folder), Thumbs, drawing helpers
  Upscale.cs                saves captures at 2× (bicubic + sharpen); 2× files are recognised by their 191 dpi tag
  CaptureOverlay.cs         frozen full-screen overlay to drag a region
  ScrollCapture.cs          scrolling-capture session, frame and toolbar
  ScrollStitcher.cs         stitches scrolled frames into one tall image
  ShelfForm.cs              the side shelf of recent captures
  PreviewPopup.cs           large view beside the shelf while the mouse rests on the preview
  HistoryForm.cs            all captures grouped by day (thumbnails decoded in parallel, cached)
  HistoryList.cs            its thumbnail list, with the pencil button on every picture
  EditorForm.cs             annotate: box / arrow / text / step / blur, zoom + hand tool
  Ocr.cs                    Tesseract (tha+eng) and Windows OCR, dark-mode preprocessing, result window
  Hotkeys.cs, HotkeyForm.cs configurable global shortcuts and their settings window
  SettingsForm.cs           settings window (auto-delete, after-capture options, OCR engine)
```

## Where the app keeps its data

Everything is next to the exe (portable): `settings.json`, `captures\<yyyy-MM-dd>\Capture_NN.png`, `tessdata\`.
If that folder is not writable (e.g. Program Files) it uses `%LOCALAPPDATA%\SnapShelf\` instead.
