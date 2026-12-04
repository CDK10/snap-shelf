<#
.SYNOPSIS
  Build the self-contained release zip: SnapShelf.exe (no .NET install needed) + Thai/English tessdata + README.

.EXAMPLE
  ./scripts/package-release.ps1                 # version from SnapShelf.csproj
  ./scripts/package-release.ps1 -Version 1.2.0  # what the release workflow does for tag v1.2.0

  Output: artifacts/SnapShelf-v<version>-win-x64.zip and artifacts/release-notes.md
#>
param(
    [string]$Version
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$proj = Join-Path $root 'src/SnapShelf/SnapShelf.csproj'
$out = Join-Path $root 'artifacts'

if (-not $Version) { $Version = ([xml](Get-Content $proj)).Project.PropertyGroup.Version | Where-Object { $_ } | Select-Object -First 1 }
if (-not $Version) { throw 'No <Version> in SnapShelf.csproj and no -Version given.' }
$name = "SnapShelf-v$Version-win-x64"
Write-Host "Packaging $name"

$publish = Join-Path $out 'publish'
$stage = Join-Path $out "stage/SnapShelf"
Remove-Item $publish, (Join-Path $out 'stage') -Recurse -Force -ErrorAction SilentlyContinue

dotnet publish $proj -c Release -r win-x64 --self-contained true `
    -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true `
    -p:Version=$Version -o $publish
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

# Thai + English OCR data ("best" models, Apache-2.0), cached between runs
$tess = Join-Path $out 'tessdata'
New-Item -ItemType Directory -Force $tess | Out-Null
foreach ($lang in 'tha', 'eng') {
    $f = Join-Path $tess "$lang.traineddata"
    if (-not (Test-Path $f)) {
        Write-Host "Downloading $lang.traineddata"
        Invoke-WebRequest "https://github.com/tesseract-ocr/tessdata_best/raw/main/$lang.traineddata" -OutFile $f
    }
}

New-Item -ItemType Directory -Force (Join-Path $stage 'tessdata') | Out-Null
Copy-Item (Join-Path $publish 'SnapShelf.exe') $stage
Copy-Item (Join-Path $tess '*.traineddata') (Join-Path $stage 'tessdata')
Copy-Item (Join-Path $root 'README.md') $stage

$zip = Join-Path $out "$name.zip"
Remove-Item $zip -ErrorAction SilentlyContinue
Compress-Archive -Path $stage -DestinationPath $zip
$sha = (Get-FileHash $zip -Algorithm SHA256).Hash

# release notes = template + checksum
$notes = (Get-Content (Join-Path $root '.github/release-template.md') -Raw -Encoding UTF8).Replace('{{VERSION}}', $Version).Replace('{{SHA256}}', $sha)
Set-Content (Join-Path $out 'release-notes.md') $notes -Encoding utf8

Write-Host ("{0}  {1:N1} MB  sha256 {2}" -f $zip, ((Get-Item $zip).Length / 1MB), $sha)
