<#
    Recupera las dos dependencias que no se guardan en el repositorio.

    Ninguna de las dos se guarda porque pesan 36 MB juntas y no son código de este
    proyecto: son binarios de terceros que se descargan igual de bien de su origen.

      roslyn   el compilador de C# 8. Windows trae uno propio en
               %WINDIR%\Microsoft.NET\Framework64, pero se quedó en C# 5 y este
               código no compila con él.

      libraw   revela negativos desde el sensor. Es OPCIONAL: si falta, esa función
               se desactiva sola y el resto del programa funciona igual.

    Uso:  .\tools\fetch-deps.ps1
#>
[CmdletBinding()]
param(
    [switch] $SkipLibRaw
)

$ErrorActionPreference = 'Stop'
$tools = Split-Path -Parent $MyInvocation.MyCommand.Definition

# TLS 1.2 explícito: Windows PowerShell 5.1 aún negocia TLS 1.0 por omisión y
# ninguno de los dos servidores lo acepta ya.
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12

function Get-Archive([string] $url, [string] $destination, [string] $what) {
    if (Test-Path -LiteralPath $destination) {
        Write-Host "  $what ya está." -ForegroundColor DarkGray
        return $false
    }

    $temp = [System.IO.Path]::GetTempFileName() + '.zip'
    Write-Host "  descargando $what…" -ForegroundColor DarkGray
    Invoke-WebRequest -Uri $url -OutFile $temp -UseBasicParsing

    [System.IO.Directory]::CreateDirectory($destination) | Out-Null
    Expand-Archive -LiteralPath $temp -DestinationPath $destination -Force
    Remove-Item -LiteralPath $temp -Force
    return $true
}

# --- Roslyn ---------------------------------------------------------------
# El .nupkg de NuGet es por dentro un .zip corriente. Se usa el paquete clásico
# «Microsoft.Net.Compilers» y no el «.Toolset»: el primero deja el compilador
# justo en tools\csc.exe, que es donde lo busca build.ps1; el segundo lo esconde
# en tasks\net472 y habría que ir a moverlo de sitio.
$roslyn = Join-Path $tools 'roslyn'
Get-Archive 'https://www.nuget.org/api/v2/package/Microsoft.Net.Compilers/3.11.0' `
            $roslyn 'el compilador de C# 8 (10 MB)' | Out-Null

if (Test-Path -LiteralPath (Join-Path $roslyn 'tools\csc.exe')) {
    Write-Host "  compilador listo." -ForegroundColor Green
} else {
    Write-Warning "No se encuentra csc.exe dentro del paquete. Revisa $roslyn."
}

# --- LibRaw ---------------------------------------------------------------
if (-not $SkipLibRaw) {
    $libraw = Join-Path $tools 'libraw'
    Get-Archive 'https://www.libraw.org/data/LibRaw-0.22.2-Win64.zip' `
                $libraw 'LibRaw (opcional)' | Out-Null

    $dll = Get-ChildItem -LiteralPath $libraw -Recurse -Filter 'libraw.dll' -File -ErrorAction SilentlyContinue |
           Select-Object -First 1
    if ($dll) {
        Write-Host "  libraw.dll listo." -ForegroundColor Green
    } else {
        Write-Warning "No se encuentra libraw.dll. El revelado desde el sensor quedará desactivado."
    }
}

Write-Host "Listo. Ahora:  .\build.ps1" -ForegroundColor Green
