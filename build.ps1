<#
    SilverSurfer — compilación

    Sin MSBuild, sin proyectos, sin restauración de paquetes: se invoca al
    compilador de C# con la lista de ficheros y se acabó. El resultado es un único
    .exe que funciona en cualquier Windows 11 tal cual, sin instalar nada.

        .\build.ps1                  compila build\SilverSurfer.exe
        .\build.ps1 -Run             compila y lo arranca
        .\build.ps1 -Test            compila y ejecuta las pruebas de formato
        .\build.ps1 -Test -Folders "E:\Fotos"   además valida contra ficheros reales
        .\build.ps1 -Clean           borra la salida
#>

param(
    [switch] $Run,
    [switch] $Test,
    [switch] $Clean,
    [switch] $Symbols,
    [string[]] $Folders = @()
)

$ErrorActionPreference = 'Stop'
$root      = Split-Path -Parent $MyInvocation.MyCommand.Definition
$srcDir    = Join-Path $root 'src'
$testDir   = Join-Path $root 'tests'
$toolsDir  = Join-Path $root 'tools'
$outDir    = Join-Path $root 'build'
$objDir    = Join-Path $outDir 'obj'
$exePath   = Join-Path $outDir 'SilverSurfer.exe'
$iconPath  = Join-Path $objDir 'SilverSurfer.ico'

# ---------------------------------------------------------------- limpieza

if ($Clean) {
    if (Test-Path $outDir) { Remove-Item $outDir -Recurse -Force }
    Write-Host "Limpio." -ForegroundColor Green
    return
}

# CreateDirectory en vez de New-Item -Force: éste último falla con «acceso denegado»
# si el directorio existe pero Windows lo tiene en estado de borrado pendiente, cosa
# que pasa al recompilar justo después de cerrar la aplicación.
[void][System.IO.Directory]::CreateDirectory($outDir)
[void][System.IO.Directory]::CreateDirectory($objDir)

# ---------------------------------------------------------------- compilador
#
# Se prefiere el Roslyn vendorizado en tools\ (admite C# 8). Si no está, se
# recurre al csc.exe que Windows ya trae, pero entonces el código moderno no
# compilará: se avisa con claridad en vez de soltar cien errores de sintaxis.

$roslyn    = Join-Path $toolsDir 'roslyn\tools\csc.exe'
$inbox     = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$langLevel = '8.0'

if (Test-Path $roslyn) {
    $csc = $roslyn
} elseif (Test-Path $inbox) {
    $csc = $inbox
    $langLevel = '5'
    Write-Warning "No se encuentra tools\roslyn; se usa el compilador de Windows (C# 5). Se esperan errores de sintaxis."
} else {
    throw "No hay compilador de C# disponible."
}

# ---------------------------------------------------------------- referencias
#
# Todo sale de Windows. Cero dependencias de terceros, cero NuGet.

$fw  = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$gac = Join-Path $env:WINDIR 'Microsoft.NET\assembly'

$references = @(
    (Join-Path $fw 'mscorlib.dll')
    (Join-Path $fw 'System.dll')
    (Join-Path $fw 'System.Core.dll')
    (Join-Path $fw 'System.Drawing.dll')
    (Join-Path $fw 'System.Windows.Forms.dll')
    (Join-Path $fw 'System.Xml.dll')
    (Join-Path $gac 'GAC_64\PresentationCore\v4.0_4.0.0.0__31bf3856ad364e35\PresentationCore.dll')
    (Join-Path $gac 'GAC_MSIL\WindowsBase\v4.0_4.0.0.0__31bf3856ad364e35\WindowsBase.dll')
    (Join-Path $gac 'GAC_MSIL\System.Xaml\v4.0_4.0.0.0__b77a5c561934e089\System.Xaml.dll')
)

foreach ($reference in $references) {
    if (-not (Test-Path $reference)) { throw "Falta un ensamblado del sistema: $reference" }
}

$refArgs = $references | ForEach-Object { "/r:$_" }

function Get-Sources([string] $folder) {
    Get-ChildItem $folder -Recurse -Filter *.cs -File | ForEach-Object { $_.FullName }
}

function Invoke-Csc([string[]] $arguments, [string] $what) {
    $output = & $csc @arguments 2>&1
    if ($LASTEXITCODE -ne 0) {
        $output | ForEach-Object { Write-Host $_ -ForegroundColor Red }
        throw "Falló la compilación de $what."
    }
    $output | Where-Object { $_ -match 'warning' } | Select-Object -First 12 |
        ForEach-Object { Write-Host "  $_" -ForegroundColor DarkYellow }
}

# /noconfig es importante: sin él, csc.exe lee el csc.rsp que hay junto a él y añade
# referencias implícitas. La compilación dejaría de depender sólo de esta lista, que es
# justo lo que se quiere evitar en un build reproducible.
# /unsafe: el revelado recorre los píxeles con punteros. Es la única parte del
# programa que lo necesita, y es la que decide si la rejilla va fluida o no.
$common = @('/nologo', '/noconfig', '/nostdlib+', '/unsafe+', "/langversion:$langLevel",
            '/platform:x64', '/warn:4')
if ($Symbols) { $common += @('/debug+', '/define:DEBUG') } else { $common += @('/optimize+', '/debug-') }

# ---------------------------------------------------------------- icono
#
# El icono se dibuja con el mismo código que usa la aplicación en ejecución
# (Ui\AppIcon.Render), compilado aquí como utilidad de construcción. Así la marca
# tiene una única definición y no puede divergir.

Write-Host "Generando icono…" -ForegroundColor DarkGray
$makeIconExe = Join-Path $objDir 'MakeIcon.exe'
$iconSources = @((Join-Path $srcDir 'Ui\AppIcon.cs'), (Join-Path $toolsDir 'MakeIcon.cs'))

Invoke-Csc ($common + @('/target:exe', "/out:$makeIconExe") + $refArgs + $iconSources) 'la utilidad de icono'
& $makeIconExe $iconPath | Out-Null
if (-not (Test-Path $iconPath)) { throw "No se ha podido generar el icono." }

# ---------------------------------------------------------------- aplicación

# Un ejecutable en marcha bloquea el fichero y csc falla con un error de E/S que no
# dice nada. Mejor detectarlo aquí y decir qué pasa.
if (Get-Process -Name 'SilverSurfer' -ErrorAction SilentlyContinue) {
    throw "SilverSurfer está en ejecución: ciérralo antes de compilar."
}

Write-Host "Compilando SilverSurfer…" -ForegroundColor DarkGray
$sources  = Get-Sources $srcDir
$manifest = Join-Path $srcDir 'app.manifest'

$appArgs = $common + @(
    '/target:winexe'
    "/out:$exePath"
    "/win32manifest:$manifest"
    "/win32icon:$iconPath"
) + $refArgs + $sources

Invoke-Csc $appArgs 'SilverSurfer'

# ---------------------------------------------------------------- LibRaw (opcional)
#
# La biblioteca que revela negativos. Es lo único que no viene de Windows, y el
# programa funciona sin ella: si falta, el revelado con los ajustes de Camera Raw se
# desactiva solo y todo lo demás sigue igual.

$libraw = Get-ChildItem (Join-Path $toolsDir 'libraw') -Recurse -Filter 'libraw.dll' -File -ErrorAction SilentlyContinue |
          Select-Object -First 1
if ($libraw) {
    Copy-Item $libraw.FullName (Join-Path $outDir 'libraw.dll') -Force
    Write-Host "  libraw.dll copiada ($([math]::Round($libraw.Length / 1KB)) KB)" -ForegroundColor DarkGray
} else {
    Write-Warning "No se encuentra libraw.dll en tools\libraw; el revelado RAW quedará desactivado."
}

$size = [math]::Round((Get-Item $exePath).Length / 1KB, 1)
Write-Host "  $exePath  ($size KB, $($sources.Count) ficheros)" -ForegroundColor Green

# ---------------------------------------------------------------- pruebas

if ($Test) {
    Write-Host "Compilando pruebas…" -ForegroundColor DarkGray

    $testExe = Join-Path $objDir 'FormatTests.exe'
    $testSources = @()
    $testSources += Get-Sources (Join-Path $srcDir 'Core')
    $testSources += Get-Sources (Join-Path $srcDir 'Formats')
    $testSources += Get-Sources (Join-Path $srcDir 'Imaging')
    $testSources += Get-Sources (Join-Path $srcDir 'Model')
    $testSources += Get-Sources (Join-Path $srcDir 'Ui')
    $testSources += Get-Sources $testDir

    Invoke-Csc ($common + @('/target:exe', "/out:$testExe") + $refArgs + $testSources) 'las pruebas'

    Write-Host ""
    & $testExe @Folders
    if ($LASTEXITCODE -ne 0) { throw "Hay pruebas que fallan." }
}

if ($Run) { Start-Process $exePath }
