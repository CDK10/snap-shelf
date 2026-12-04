# Releasing

Releases are built by GitHub Actions (`.github/workflows/release.yml`) when a version tag is pushed.

1. Bump `<Version>` in `src/SnapShelf/SnapShelf.csproj` (e.g. `1.1.0`) and commit.
2. Tag and push:

   ```powershell
   git tag v1.1.0
   git push origin main v1.1.0
   ```

3. The workflow builds `SnapShelf-v1.1.0-win-x64.zip` (self-contained exe + Thai/English `tessdata` + README)
   and publishes the release with the notes from `.github/release-template.md` and the zip's SHA-256.

The version in the exe comes from the tag, so a forgotten csproj bump still gives the right number.

## Try the package without releasing

- Locally: `./scripts/package-release.ps1` → `artifacts/SnapShelf-v<version>-win-x64.zip`
- On GitHub: Actions → **Release** → **Run workflow** → download the zip from the run's artifacts.

## Notes

- The exe is not code-signed, so Windows SmartScreen warns on first run (More info → Run anyway).
- Build paths are mapped to `/_/SnapShelf/` (`PathMap` in the csproj), so no local folder or user name ends up in the binary.
- `tessdata` comes from [tesseract-ocr/tessdata_best](https://github.com/tesseract-ocr/tessdata_best) (Apache-2.0).
