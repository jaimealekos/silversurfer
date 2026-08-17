# SilverSurfer

Explorador de fotografía para Windows 11. Hace lo que de verdad se usa de Adobe Bridge
—navegar, mirar, seleccionar y mandar a revelar— en **un solo `.exe` de 260 KB**.

```
Adobe Bridge      ~2,5 GB instalados     600 MB – 1,5 GB de RAM     8–20 s de arranque
SilverSurfer            260 KB, un .exe          45 – 95 MB de RAM        ~0,3 s
```

Sin instalador, sin runtime que descargar, sin dependencias de terceros.

![SilverSurfer](docs/silversurfer.png)

---

## Descargar

Desde la [página de versiones](../../releases/latest): un `.zip`, se descomprime y se hace
doble clic en **`Ejecutar SilverSurfer.cmd`**. A partir de ahí ya se puede abrir el `.exe`
directamente.

> **Por qué un `.cmd` la primera vez.** Windows marca todo lo que se descarga, y al abrir
> un `.exe` sin firma digital muestra el aviso *«Windows protegió su PC»*. No es un virus
> —Defender lo analiza y lo da por limpio—, es que firmar cuesta unos 300 € al año. El
> `.cmd` quita esa marca, que es lo mismo que hacer *clic derecho → Propiedades →
> Desbloquear* en cada fichero, y arranca el programa. Sólo hace falta una vez.

Requiere Windows 10/11 de 64 bits. El .NET Framework 4.8 ya viene con el sistema.

**No hay versión para macOS**, y no es por falta de ganas: ver [más abajo](#macos).

---

## Qué hace

- Navega por discos y carpetas con los iconos del propio Explorador.
- Miniaturas de **JPG, PNG, BMP, TIF, GIF, WebP** y de **RAW** de Sony (ARW, SR2, SRF),
  Canon (CR2, CR3, CRW) y Nikon (NEF, NRW) — más DNG, RAF, ORF, RW2, PEF, SRW, 3FR, IIQ.
- Vista grande con zoom y paneo. Con varias fotos seleccionadas, mosaico para comparar.
- **Metadatos EXIF**: cámara, objetivo, velocidad, abertura, ISO, focal, fecha, GPS.
- **Estrellas y diez etiquetas de color** en sidecars `.xmp`, compatibles con Bridge,
  Lightroom y digiKam.
- **Aplica el revelado de Camera Raw** guardado en el `.xmp` a las miniaturas y la previa.
- **Gira** y **renombra** sin salir del programa, llevándose el `.xmp` con la foto.
- **Envía a Photoshop** —o a lo que configures— uno o varios RAW de una vez.

Lo que **no** hace, a propósito: catalogar, revelar, editar, exportar ni publicar. Ahí es
donde Bridge se volvió un elefante.

**No escribe nunca dentro de tus fotos.** La única excepción es girar un JPEG o un TIFF:
se reescriben dos bytes de la etiqueta EXIF de orientación, sin recodificar la imagen.

---

## Atajos

| | | | |
|---|---|---|---|
| `↑ ↓ ← →` | moverse | `Ctrl + 1…5` | estrellas (`Ctrl+0` quita) |
| `Mayús` + flechas | extender selección | `Ctrl + Mayús + 1…0` | etiqueta de color |
| `Ctrl + A` | seleccionar todo | `L` / `R` | girar izquierda / derecha |
| `Intro` / `F11` | vista grande | `F2` | cambiar el nombre |
| `Esc` | salir de la vista grande | `Ctrl + Intro` | enviar a la aplicación |
| `0` · `1` | ajustar · 100 % | `A V M N` | árbol · previa · metadatos · nombres |
| `Ctrl` + rueda | tamaño de miniatura | `D` | revelar el RAW desde el sensor |
| `Retroceso` · `Alt + ←` | subir · atrás | `F5` · `Ctrl + L` · `Ctrl + ,` | releer · ruta · ajustes |

### Etiquetas de color

`1` verde · `2` amarillo · `3` rojo · `4` azul · `5` morado · `6` naranja · `7` magenta ·
`8` gris · `9` negro · `0` blanco.

Tres bloques con sentido: **1–3** descarte rápido, **4–7** estado de edición, **8–10**
destino final. Las cinco primeras las entienden Bridge y Lightroom; las diez, digiKam.
El dialecto de escritura se elige en *Ajustes → Etiquetas de color*, porque `xmp:Label`
guarda texto libre y un Bridge en español escribe `"Aprobado"` donde digiKam espera
`"Green"`.

---

## Claro y oscuro

El **primer botón de la barra** alterna entre los dos modos. Es el mismo diseño con la luz
apagada: no cambia ninguna medida, sólo la paleta. Cambiar de modo reinicia el programa
—hay cosas que Windows decide al arrancar— y vuelve a la foto en la que estabas.

Para verlos sin tocar el ajuste guardado: `SilverSurfer.exe --tema=1 "D:\Fotos"`.

---

## La letra pequeña del botón XMP

Camera Raw revela desde los datos crudos del sensor. Aquí se parte de la vista previa JPEG
que la cámara metió dentro del RAW, ya revelada por ella. Sobre esa imagen:

| | |
|---|---|
| **Exacto** | curvas de tono, recorte, ángulo, blanco y negro |
| **Exacto en la vista grande** | exposición, revelada desde el sensor con LibRaw |
| **Aproximado** | contraste, altas luces, sombras, blancos, negros, intensidad, saturación |
| **No se puede** | **balance de blancos** (temperatura y matiz) |

El porqué del balance de blancos —dos intentos, los dos fallidos, con las medidas— está en
[DESIGN.md](DESIGN.md#8-ter).

---

## Compilar

No hace falta Visual Studio, ni el SDK de .NET, ni restaurar paquetes.

```powershell
.\tools\fetch-deps.ps1   # una vez: baja el compilador de C# 8 y LibRaw
.\build.ps1              # genera build\SilverSurfer.exe
.\build.ps1 -Run         # compila y arranca
.\build.ps1 -Test        # 118 comprobaciones, sin marco de pruebas
.\release.ps1 -Version 1.0
```

Para validar el parseador contra fotos de verdad:

```powershell
.\build.ps1 -Test -Folders "E:\Fotos\Sony", "decode:E:\Fotos\Canon"
```

Las decisiones de diseño y sus porqués —incluido por qué un RAW no hace falta revelarlo
para verlo— están en **[DESIGN.md](DESIGN.md)**.

---

## macOS

**No la hay, y no es un «todavía no».** SilverSurfer es WinForms sobre .NET Framework 4.8,
pinta su interfaz a mano y decodifica con WIC, el motor de imagen de Windows. Nada de eso
existe fuera de Windows: no es cuestión de recompilar, sino de reescribir la interfaz
entera y sustituir el descodificador.

Lo que **sí** es portable es el corazón del asunto: `src/Formats` —los parseadores de TIFF,
EXIF, ISO-BMFF y los contenedores RAW, unas 2.000 líneas— es C# puro sin una sola llamada a
Windows. Un puerto realista sería .NET 8 + [Avalonia](https://avaloniaui.net) reutilizando
esa capa y cambiando WIC por SkiaSharp. Es trabajo de días, no de un rato.

---

## Dónde guarda sus cosas

```
%APPDATA%\SilverSurfer\        ajustes (texto plano, editable a mano) y traza de errores
%LOCALAPPDATA%\SilverSurfer\   caché de miniaturas, prescindible
```

Desinstalar es borrar el `.exe` y esas dos carpetas. No toca el registro de Windows.

---

## Créditos y licencia

[LibRaw](https://www.libraw.org) 0.22.2, bajo LGPL 2.1, usada como biblioteca dinámica sin
modificar y **prescindible**: si se borra `libraw.dll`, el programa sigue funcionando sin
el revelado desde el sensor.

El resto del código todavía no lleva licencia asignada.
