<#
    Empaqueta lo que se sube a la página de versiones de GitHub.

    Un .zip y no un .exe suelto a propósito: el .zip lleva dentro el lanzador que
    quita la marca de «descargado de internet», y así la primera ejecución no
    tropieza con el aviso de SmartScreen.

    Uso:  .\release.ps1 -Version 1.0
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string] $Version
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Definition
$build = Join-Path $root 'build'
$dist  = Join-Path $root 'dist'

& (Join-Path $root 'build.ps1')
if ($LASTEXITCODE -ne 0 -and $null -ne $LASTEXITCODE) { throw "La compilación ha fallado." }

$exe = Join-Path $build 'SilverSurfer.exe'
if (-not (Test-Path -LiteralPath $exe)) { throw "No está $exe." }

$name  = "SilverSurfer-$Version-win-x64"
$stage = Join-Path $dist $name

if (Test-Path -LiteralPath $stage) { Remove-Item -LiteralPath $stage -Recurse -Force }
[System.IO.Directory]::CreateDirectory($stage) | Out-Null

Copy-Item $exe $stage
$dll = Join-Path $build 'libraw.dll'
if (Test-Path -LiteralPath $dll) { Copy-Item $dll $stage }
else { Write-Warning "Sin libraw.dll: el paquete irá sin revelado desde el sensor." }

Copy-Item (Join-Path $root 'packaging\Ejecutar SilverSurfer.cmd') $stage
Copy-Item (Join-Path $root 'packaging\LEEME.txt') $stage

$zip = Join-Path $dist "$name.zip"
if (Test-Path -LiteralPath $zip) { Remove-Item -LiteralPath $zip -Force }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip

$hash = (Get-FileHash -LiteralPath $zip -Algorithm SHA256).Hash
$size = [math]::Round((Get-Item -LiteralPath $zip).Length / 1KB)

Write-Host ""
Write-Host "  $zip  ($size KB)" -ForegroundColor Green
Write-Host "  SHA-256  $hash" -ForegroundColor DarkGray
