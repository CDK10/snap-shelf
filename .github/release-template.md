## SnapShelf v{{VERSION}}

Windows screenshot tool: captures go to a small shelf on the side of the screen, with history, annotate, scrolling capture and Thai + English OCR.

### ติดตั้ง / Install
1. Download **SnapShelf-v{{VERSION}}-win-x64.zip** below and extract it to a folder you can write to (e.g. `C:\Tools\SnapShelf\`).
2. Run `SnapShelf.exe` — the icon appears in the system tray. Press `Ctrl+Shift+S` to capture.
3. If Windows SmartScreen warns (the exe is not code-signed): **More info → Run anyway**.

- No .NET install needed (self-contained). Windows 10 1809+ / 11, 64-bit.
- Thai OCR: install Tesseract once — `winget install UB-Mannheim.TesseractOCR`. Thai + English language data is already in the zip (`tessdata\`). Without Tesseract, OCR falls back to Windows OCR (English only).
- Updating: close SnapShelf (tray icon → Exit) and replace `SnapShelf.exe`; captures and settings next to it are kept.

SHA-256 (zip): `{{SHA256}}`
