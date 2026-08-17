@echo off
rem ---------------------------------------------------------------------------
rem  Windows marca todo lo que baja de internet, y al abrir un .exe sin firma
rem  digital muestra el aviso azul "Windows protegio su PC". No es un virus: es
rem  que este programa no lleva un certificado de firma de codigo, que cuesta
rem  unos trescientos euros al ano.
rem
rem  Esto quita esa marca -exactamente lo mismo que hacer clic derecho sobre
rem  cada fichero, Propiedades, Desbloquear- y arranca el programa.
rem
rem  Solo hace falta la primera vez.
rem ---------------------------------------------------------------------------
setlocal
set "AQUI=%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -Command ^
  "Get-ChildItem -LiteralPath $env:AQUI -File | Unblock-File" 2>nul

if not exist "%AQUI%SilverSurfer.exe" (
    echo No encuentro SilverSurfer.exe junto a este archivo.
    echo Descomprime el .zip entero antes de ejecutarlo.
    pause
    exit /b 1
)

start "" "%AQUI%SilverSurfer.exe"
