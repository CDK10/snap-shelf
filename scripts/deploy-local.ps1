<#
.SYNOPSIS
  Build and install SnapShelf on this machine: replaces the running copy and starts it again.

.EXAMPLE
  ./scripts/deploy-local.ps1                       # installs to C:\Tools\SnapShelf
  ./scripts/deploy-local.ps1 -Target D:\Apps\SnapShelf

  Framework-dependent build (needs the .NET 8 Desktop Runtime). The previous exe is kept as SnapShelf.old.exe.
#>
param(
    [string]$Target = 'C:\Tools\SnapShelf'
)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dist = Join-Path $root 'dist'

dotnet publish (Join-Path $root 'src/SnapShelf/SnapShelf.csproj') -c Release -r win-x64 --self-contained false `
    -p:PublishSingleFile=true -o $dist
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed' }

Get-Process SnapShelf -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 800
New-Item -ItemType Directory -Force $Target | Out-Null
$exe = Join-Path $Target 'SnapShelf.exe'
if (Test-Path $exe) { Copy-Item $exe (Join-Path $Target 'SnapShelf.old.exe') -Force }
Copy-Item (Join-Path $dist 'SnapShelf.exe') $exe -Force

# Started through explorer.exe so it is not a child of this shell / IDE (and survives it closing).
explorer.exe $exe
Write-Host "Installed and started $exe"
