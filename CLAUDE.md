# SnapShelf — guide for Claude

Windows screenshot tool, C# WinForms on .NET 8 (`net8.0-windows10.0.19041.0`, PerMonitorV2). Source in `src/SnapShelf/`.
Layout and file roles: `docs/development.md`. Release process: `docs/releasing.md`. User guide (Thai): `README.md`.

## Build / install / release

- Build: `dotnet build SnapShelf.sln -c Release`
- Install on this machine: `./scripts/deploy-local.ps1` (stops the running copy, keeps `SnapShelf.old.exe`, copies to
  `C:\Tools\SnapShelf`, restarts). It launches through `explorer.exe` on purpose: a copy started from Claude's shell is a
  child process and disappears when the session closes.
- Release: bump `<Version>` in the csproj, then push tag `vX.Y.Z` → `.github/workflows/release.yml` publishes the zip.
  Local dry run: `./scripts/package-release.ps1` → `artifacts/`.

## Conventions

- UI text is English; the README is Thai. Keep both in step when a feature changes (README menu table, hotkeys, settings).
- Settings live in `Settings` (`Core.cs`) and are saved to `settings.json` next to the exe; new settings need a default.
- Hotkeys are defined once in `HotkeyMap.All` (`Hotkeys.cs`); the tray menu, shelf hint and Hotkeys window read from it.
- Long work (PNG decoding, OCR) runs off the UI thread and comes back with `BeginInvoke`.
- Files are CRLF (see `.gitattributes`). Commit messages: `feat:`, `fix:`, `docs:`, `chore:`, `ci:`.
- Never commit captures, `settings.json`, `bin/`, `obj/`, `dist/` or `artifacts/`.
