# SilverSurfer — Documento de diseño

> Explorador de fotografía para Windows 11. Ligero, rápido, sin instalación.
> Un `.exe` de ~500 KB, cero dependencias de terceros.

---

## 1. Objetivo y no-objetivos

### Objetivo
Sustituir el 90 % del uso real de Adobe Bridge (navegar, mirar, seleccionar, mandar
a revelar) con el 1 % de su peso.

Funciones que entran:

| # | Función |
|---|---------|
| 1 | Navegar por el árbol de discos y carpetas |
| 2 | Rejilla de miniaturas: JPG/JPEG/JPE/JFIF, PNG, BMP, TIF/TIFF, GIF, WEBP |
| 3 | Miniaturas de RAW: **Sony** (ARW/SR2/SRF), **Canon** (CR2/CR3/CRW), **Nikon** (NEF/NRW) — más DNG, RAF, ORF, RW2, PEF, SRW de propina |
| 4 | Visualización grande con zoom y paneo |
| 5 | Panel de metadatos EXIF |
| 6 | Enviar la selección a Photoshop (→ Camera Raw) o a los editores configurados |

### No-objetivos (deliberados)
Catalogar, colecciones, palabras clave, revelado, edición, exportación, sincronización,
publicación, salida a PDF, procesos por lotes, base de datos. **Nada de eso.** Ahí es
donde Bridge se ha vuelto un elefante.

Dentro de las fotos **no se escribe jamás**, con la única excepción de girar un JPEG o un
TIFF: dos bytes de la etiqueta EXIF de orientación, sin recodificar la imagen. Sobre el
archivo entero sí se hace lo que el usuario ordene —renombrar, copiar, mover—, porque un
explorador que no pudiera no sería un explorador. Nada de eso ocurre solo.

---

## 2. Decisión tecnológica

Requisito duro: *ligero como una pluma* y *el producto final es un .exe para Win11*.

| Opción | Peso del .exe | RAM en reposo | Arranque | Veredicto |
|--------|---------------|---------------|----------|-----------|
| Electron / Tauri+web | 90–200 MB | 250–500 MB | 1,5–3 s | ✗ el problema que queremos evitar |
| .NET 8 self-contained (WPF) | 70–90 MB | 90–140 MB | 0,6–1 s | ✗ pesado en disco, requiere SDK |
| **.NET Framework 4.8 + WinForms + WIC** | **~0,5 MB** | **~45 MB** | **~0,3 s** | **✓** |
| C++/Win32 + Direct2D | ~1 MB | ~30 MB | ~0,15 s | ✓ pero no hay compilador C++ en la máquina |

**Elegido: .NET Framework 4.8, x64, WinForms con pintado propio.**

Razones de ingeniería, no de moda:

1. **.NET Framework 4.8 viene preinstalado en Windows 11.** No hay runtime que
   distribuir, ni instalador, ni carpeta de 200 ficheros. El `.exe` se copia y funciona.
2. Sus ensamblados están **pre-compilados a nativo (NGEN) en la GAC**, así que el
   arranque no paga JIT del framework.
3. El compilador **`csc.exe` está dentro de Windows**
   (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319`). Se compila sin instalar nada.
4. **WIC** (Windows Imaging Component), el motor de imagen del propio sistema, hace
   decodificación JPEG **escalada por DCT**: pedir una miniatura de 400 px de un JPEG de
   6000 px cuesta ~1/40 de lo que cuesta decodificarlo entero. Es *la* optimización que
   hace que la rejilla vuele.
5. WinForms con pintado propio (GDI+) es una capa finísima sobre USER32. Sin XAML, sin
   árbol visual, sin binding, sin composición.

Consecuencia asumida: el compilador in-box es **C# 5**. Sin interpolación de cadenas, sin
`?.`, sin miembros con cuerpo de expresión. Se escribe C# clásico y explícito — lo cual,
para este encargo, es más rasgo que defecto.

### Dependencias — la lista completa

| Ensamblado | De dónde sale | Para qué |
|---|---|---|
| `mscorlib`, `System`, `System.Core` | Windows | base |
| `System.Drawing` | Windows | GDI+: pintado y `Bitmap` |
| `System.Windows.Forms` | Windows | ventana, bucle de mensajes, TreeView |
| `PresentationCore`, `WindowsBase`, `System.Xaml` | Windows | envoltorio administrado de **WIC** (`BitmapImage`, decodificación escalada) |

**Terceros: ninguno.** Ni NuGet, ni LibRaw, ni ExifTool, ni SkiaSharp. Todo el parseo de
TIFF/EXIF/RAW es código propio (§4), que es a la vez lo más ligero y lo más rápido.

---

## 3. Arquitectura

Cinco capas, dependencia estrictamente en una dirección. Ninguna capa conoce a la de
arriba. `Core` y `Formats` no saben que existe una interfaz gráfica.

```
                    ┌─────────────────────────────────────┐
                    │               Ui                    │  WinForms, GDI+
                    │  MainForm · FolderTreeView          │
                    │  ThumbnailGridView · PreviewView    │
                    │  MetadataView · SettingsDialog      │
                    └──────────────────┬──────────────────┘
                                       │
                    ┌──────────────────┴──────────────────┐
                    │              Model                  │  estado de sesión
                    │  MediaItem · FolderModel · Selection│
                    └──────────────────┬──────────────────┘
                                       │
                    ┌──────────────────┴──────────────────┐
                    │             Imaging                 │  píxeles
                    │  ImageLoader · ThumbnailProvider    │
                    │  ThumbnailStore · Orientation       │
                    └────────┬───────────────────┬────────┘
                             │                   │
          ┌──────────────────┴────────┐  ┌───────┴─────────────────────┐
          │         Formats           │  │            Core             │
          │  DataSource · TiffReader  │  │  Settings · IniFile         │
          │  ExifParser · RawPreview  │  │  WorkQueue · LruCache       │
          │  Jpeg · Bmff · FileTypes  │  │  EditorLauncher · AppPaths  │
          └───────────────────────────┘  └─────────────────────────────┘
                    bytes puros                infraestructura
```

Reglas que no se rompen:

- `Formats` no referencia `System.Drawing` ni WinForms. Sólo lee bytes.
- `Core` no referencia `System.Drawing` ni WinForms (las coordenadas de ventana se
  guardan como enteros sueltos, no como `Rectangle`).
- `Imaging` es el **único** sitio donde se toca WIC/GDI+ para decodificar.
- `Ui` no abre ficheros: se lo pide a `Model` / `Imaging`.

El decodificador está aislado tras `ImageLoader`. Si mañana se quiere bajar a WIC por COM
directo y quitar `PresentationCore`, se cambia un fichero.

---

## 4. La pieza clave: miniaturas de RAW sin revelar el RAW

Un `.ARW` de 60 MB tiene dentro un JPEG completo que la propia cámara ya generó. Bridge,
Lightroom y el Explorador de Windows hacen todos lo mismo: **no demosaican nada para la
miniatura, extraen ese JPEG**. Demosaicar cuesta ~800 ms por foto; extraer el JPEG
embebido cuesta ~15 ms.

Por eso SilverSurfer no necesita LibRaw ni dcraw ni el códec RAW de la Store: sólo un
parseador de contenedores de 400 líneas.

### 4.1 Contenedores soportados

```
              ┌── II*\0  ó  MM\0*  ──►  TIFF                 ARW SR2 SRF · CR2 · NEF NRW
              │                                              DNG PEF SRW ORF 3FR IIQ
  cabecera ───┼── ....ftyp + 'crx '  ──►  ISO-BMFF           CR3
              │
              ├── FUJIFILMCCD-RAW    ──►  RAF                RAF
              │
              └── (desconocido)      ──►  barrido bruto      cualquier otro
```

**Rama TIFF.** Se recorre la cadena de IFDs, más los `SubIFD` (tag 0x014A) y el
`Exif IFD` (0x8769). En cada IFD se recogen candidatos a JPEG:

- `JPEGInterchangeFormat` (0x0201) + `JPEGInterchangeFormatLength` (0x0202)
- `StripOffsets` (0x0111) + `StripByteCounts` (0x0117) cuando `Compression` (0x0103) ∈ {6, 7} y hay una sola tira

Cada candidato se valida (`FF D8 FF`), se le lee el `SOFn` para saber su tamaño real, y se
elige **el de mayor área**. Este único algoritmo cubre correctamente los tres fabricantes
pedidos, que colocan la vista previa en sitios distintos:

| Formato | Dónde está la previa grande |
|---|---|
| Sony ARW | IFD0, tags 0x0201/0x0202 |
| Canon CR2 | IFD0, `StripOffsets` con `Compression = 6` |
| Nikon NEF/NRW | dentro de un `SubIFD` con `Compression = 6` (el 0x0201 de IFD0 es sólo 160×120) |
| Adobe DNG | `SubIFD` con `NewSubfileType = 1` |

Elegir por área, y no por "el primero que aparezca", es lo que evita acabar mostrando la
miniatura de 160×120 de un NEF.

**Pero elegir por área tiene una trampa, y costó cara.** Los CR2 guardan *el propio
negativo* como **JPEG sin pérdida** (`SOF3`). Es un JPEG legítimo: tiene su `SOI`, su
`SOFn` y sus dimensiones declaradas, así que pasa cualquier validación superficial — y
suele ser el bloque más grande del fichero. En un **Canon 350D**, cuya previa incrustada
son 1536×1024, el negativo en SOF3 declara 1758×2328 y **ganaba por área**. Se le entregaba
al descodificador algo que no sabe pintar; WIC contestaba *«Unsupported color conversion
request»* y la celda se quedaba en blanco. Las doce fotos de una carpeta de 350D, vacías.

El fallo sobrevivió a las pruebas contra ficheros reales porque se validaron con un **5D
Mark II**, cuya previa incrustada tiene 21 MP y le gana holgadamente al negativo. Una sola
cámara no es una muestra.

La corrección es de una línea y va en el sitio correcto —el validador de JPEG, no el
selector—: se aceptan sólo los marcos que un descodificador corriente sabe pintar, es decir
`SOF0` (línea base), `SOF1` (secuencial extendido) y `SOF2` (progresivo). Quedan fuera el
sin pérdida, los diferenciales y los aritméticos, que WIC tampoco descodificaría. La
prueba de regresión monta un CR2 sintético cuyo señuelo SOF3 es cuatro veces mayor que la
previa buena.

**Rama CR3 (ISO-BMFF).** Canon abandonó TIFF en la serie R. Se recorren cajas
recursivamente (`moov`, `trak`, `mdia`, `minf`, `stbl`, y `uuid` — que lleva 16 bytes de
UUID antes de sus hijos) buscando dos cosas:

1. La caja `PRVW` (previa de 1620×1080) y `THMB` (miniatura pequeña).
2. Mejor aún: las tablas de muestras (`stsd`/`stsz`/`stco`/`co64`) de cada `trak`. La
   pista de vídeo nº 1 de un CR3 es un **JPEG a resolución completa** dentro de `mdat`.
   Se coge la primera muestra de cada pista, se comprueba si empieza por `FF D8 FF`, y se
   escoge la mayor.

Así el CR3 también da previa a resolución completa, no sólo la de 1620 px.

**Red de seguridad.** Si nada de lo anterior encuentra un JPEG válido, se barren los
primeros 48 MB buscando pares `FF D8 FF` … `FF D9`, se validan por cabecera `SOFn` y se
coge el mayor. Cubre formatos que no conocemos sin escribir código específico para ellos.

**Último recurso.** Si tampoco hay JPEG embebido, se intenta decodificar el RAW con WIC
directamente — que funcionará si el usuario tiene instalada la *Raw Image Extension* de
Microsoft. Si no, la celda muestra un marcador y sigue adelante. Nada se cuelga.

### 4.2 EXIF

Un único parseador de IFDs sirve para todo, porque EXIF *es* TIFF:

- **JPEG** → se busca el segmento `APP1` con firma `Exif\0\0`; ahí empieza un TIFF.
- **TIFF y RAW basados en TIFF** → el fichero ya es un TIFF.
- **CR3** → las cajas `CMT1` (IFD0) y `CMT2` (Exif IFD) contienen sendos TIFF.

### 4.3 Lectura sin cargar el fichero en memoria

Un RAW son 30–120 MB. `File.ReadAllBytes` sobre una carpeta de 500 RAWs sería suicida.
`DataSource` es una abstracción de acceso aleatorio con una **ventana deslizante de 64 KB**:
las lecturas pequeñas (tags, cabeceras de caja) salen de la ventana sin tocar disco; las
grandes (el blob JPEG) se leen directas. Dos implementaciones, `FileDataSource` y
`MemoryDataSource`, misma interfaz.

Coste de leer los metadatos + localizar la previa de un RAW: **3 o 4 lecturas de disco**.

---

## 5. Concurrencia

Un solo hilo de interfaz. Ningún `lock` en el camino de pintado.

```
   Hilo de UI                      WorkQueue (N = ProcessorCount-1, 2..8)
   ──────────                      ────────────────────────────────────────
   OnPaint
     └─ pide visibles ──────────►  pila LIFO (lo último pedido = lo que se ve)
                                     │
                                     ├─ ¿está en caché de disco?  ──► sí: cargar (~2 ms)
                                     │                                no: ↓
                                     ├─ RawPreview.Extract  (RAW)
                                     ├─ WIC decode escalado
                                     ├─ aplicar orientación EXIF
                                     └─ guardar en caché de disco
                                     │
     Invoke ◄────────────────────────┘
     └─ item.Thumbnail = bmp;  LRU.Put(item);  Invalidate(celda)
```

Tres decisiones concretas:

1. **Cola LIFO, no FIFO.** Si el usuario baja de golpe 40 filas, lo último que ha pedido
   es lo que tiene delante de los ojos. Una FIFO le haría esperar a que terminen 400
   miniaturas que ya no mira.
2. **Generaciones.** Cambiar de carpeta incrementa un contador; los trabajos en vuelo de
   generaciones viejas se descartan al terminar en vez de intentar cancelarse.
3. **El `Bitmap` sólo lo tocan el hilo de UI.** El trabajador produce el objeto y lo
   entrega por `Invoke`; la inserción en el LRU y la **liberación por desalojo ocurren
   siempre en el hilo de UI**. Así es imposible que se libere un `Bitmap` mientras se está
   pintando. Es la clase de carrera que hace que un visor "se cierre solo" cada media hora.

---

## 6. Caché de miniaturas — dos niveles

| Nivel | Dónde | Contenido | Política |
|---|---|---|---|
| L1 | RAM | `Bitmap` GDI+ **al tamaño exacto de celda** | LRU acotado por bytes (~160 MB por defecto) |
| L2 | `%LOCALAPPDATA%\SilverSurfer\thumbs` | JPEG q=85, lado mayor **400 px** | acotado por tamaño, purga manual |

La separación tiene un motivo: L2 es *independiente del zoom*. Mover el deslizador de
tamaño invalida L1 (hay que re-escalar) pero **no** L2, así que re-generar la rejilla
entera cuesta ~2 ms por celda leyendo de disco, en vez de volver a abrir los RAW.

Clave de L2: `SHA1(ruta | tamaño | fecha_modificación)`. Si el fichero cambia, la clave
cambia y la entrada vieja simplemente deja de usarse. Sin invalidación explícita, sin
base de datos, sin proceso de mantenimiento.

Mientras se re-genera L1 tras un cambio de zoom, se sigue pintando el bitmap antiguo
escalado. La rejilla nunca parpadea en blanco.

---

## 7. Interfaz

```
┌──────────────────────────────────────────────────────────────────────────┐
│ ◐ XMP ⟳ │ D:\Fotos\2026\Agosto          │ ▭─── │ Orden ▾ │ Enviar a ▾ │⚙│
├───────────────┬──────────────────────────────────┬───────────────────────┤
│ ▾ Escritorio  │  ┌────┐  ┌────┐  ┌────┐  ┌────┐  │                       │
│ ▾ Imágenes    │  │    │  │    │  │▓▓▓▓│  │    │  │                       │
│ ▾ C:          │  └────┘  └────┘  └────┘  └────┘  │                       │
│ ▾ D: Datos    │  _1234    _1235    _1236   _1237  │      previsual        │
│   ▾ Fotos     │  ★★★★     ★★ ●              ●     │       grande          │
│     ▾ 2026    │                                   │    (zoom / paneo)     │
│       Agosto  │  ┌────┐  ┌────┐  ┌────┐  ┌────┐  │                       │
│               │  │    │  │  ┌─────────────────┐  │                       │
│               │  └────┘  └──│ _1236.ARW       │  │                       │
├───────────────┤  _1238    _1│ ★★★★☆ ● Selecc. │  │                       │
│ ▾ Metadatos   │             │ 6048×4024 24 MP │  │                       │
│ ARCHIVO       │  ┌────┐  ┌──│ ILCE-7RM5       │  │                       │
│  Nombre  _1236│  │    │  │  │ 1/250 f/2,8 400 │  │                       │
│  Tamaño 48 MB │  └────┘  └──└─────────────────┘  │                       │
├───────────────┴──────────────────────────────────┴───────────────────────┤
│ 412 elementos · 3 seleccionados · 1,2 GB          Enviar a: Photoshop     │
└──────────────────────────────────────────────────────────────────────────┘
```

El panel de metadatos vive **plegado al pie de la columna del árbol**, no bajo la vista
previa: así la previa se queda con toda la altura de la ventana, que es lo que se mira. El
vistazo rápido lo cubre el globo emergente, que aparece tras medio segundo de reposo del
ratón sobre una miniatura o sobre la previa; ambos comparten generador de filas con el
panel para que nunca digan cosas distintas.

Con **más de una foto seleccionada** la vista grande pasa a mosaico. El reparto en filas
y columnas no se decide «a ojo» —la raíz cuadrada del número— sino probando todas las
combinaciones y puntuando cada una por el tamaño al que quedaría una foto de 3:2: en un
panel alto y estrecho, repartir por la raíz desperdicia la mitad del espacio. Con dos
fotos en un panel de 1150×900, por ejemplo, gana una columna de dos filas (675×450 cada
una) frente a dos columnas (575×383).

Las imágenes del mosaico se sirven de la **caché de miniaturas** siempre que la celda no
supere sus 512 px, de modo que comparar doce tomas cuesta milisegundos en vez de doce
decodificaciones; por encima de ese tamaño se decodifica a la resolución de la celda. Se
entregan una a una según llegan, así que la rejilla se rellena a la vista en lugar de
aparecer de golpe al final.

Redimensionar **recoloca pero no recarga**: las imágenes ya cargadas se reescalan al
pintar, y sólo se vuelve a decodificar si cambia cuántas caben o si las celdas crecen más
de un 25 %. Sin eso, arrastrar el divisor recargaría el mosaico entero en cada píxel de
movimiento.

El ancho de la previa **no se guarda en píxeles**: por omisión vale lo mismo que la
rejilla, y el reparto se rehace en cada cambio de tamaño de ventana. Un número fijo se
queda corto en un monitor ancho y se come la rejilla en uno estrecho; media pantalla es
media pantalla en cualquiera.

El ajuste guardado usa el cero como «reparto automático». En cuanto el usuario arrastra
el divisor se anota su medida y el automatismo se apaga — la decisión explícita de una
persona siempre gana a la regla. El arrastre parte del ancho **realmente pintado**, no del
guardado; si partiera del cero, el primer tirón daría un salto brusco.

Que el panel esté plegado no es sólo estética: si no está desplegado, tampoco se leen los
EXIF al mover la selección. Recorrer una carpeta con las flechas no abre ningún fichero.

Tres paneles redimensionables, tema oscuro neutro (gris sin tinte: un fondo con color
falsea la percepción del color de la foto — es la razón por la que Bridge, Lightroom y
Capture One son grises).

### 7.1 El diseño y sus dos modos

Ninguna constante de color vive ya en el código de pintado: todas están en
`ThemePreset`, y `Theme` no hace más que servir la que esté en vigor. Cambiar de modo no
toca ni una línea de dibujo.

Un preset no es sólo una paleta. Lleva también la **densidad** (`Spacing`, `TextScale`),
el **tratamiento de la celda** (desnuda, ficha o marco), cómo se **señala la selección**
(relleno, contorno o marca al margen) y si Windows debe pintar el cromo en claro o en
oscuro. Eso es lo que permitió comparar diseños de verdad distintos —y no cuatro tintes
del mismo— antes de elegir.

El elegido es la **hoja de contactos**: celda con marco fino alrededor de la foto,
selección marcada al margen como a lápiz, nombre en tipo de máquina y densidad 0,72, que
mete cerca de un 40 % más de fotos por pantalla que una rejilla de fichas.

De ese diseño hay dos modos, y son **el mismo diseño con la luz apagada**: idénticas
métricas, marco, tipografía y densidad; sólo cambia la paleta. Dos detalles impiden que
sea un simple «invertir»:

- **El marco de la foto cambia de bando.** En claro es tinta sobre papel (más oscuro que
  el fondo); en oscuro tiene que ser más claro que el fondo, o la foto se derrama sobre el
  negro.
- **El negro es cálido, no neutro.** El gris frío que pide un visor de color choca con el
  rojo de lápiz graso, que es lo que identifica a este diseño y se conserva en los dos
  modos.

El modo claro contradice a propósito la regla del gris neutro que siguen Bridge, Lightroom
y Capture One. No es un descuido: sobre papel se juzga peor el color, pero se juzga mejor
la **composición y el contraste**, que es lo que se mira en un primer pase de descarte.
Son dos trabajos distintos y por eso hay dos modos.

El interruptor es el **primer botón de la barra**, un círculo medio relleno cuya mitad
llena cambia de lado con el modo: el botón dice a la vez qué hace y dónde estás. Los tres
botones de la izquierda van ordenados por frecuencia de uso **creciente hacia dentro** —
modo, XMP, recargar—, de modo que el más raro de los tres, y el único con atajo propio
(`F5`), queda lejos del borde donde se pulsa por descuido.

**Cambiar de modo reinicia el programa.** El modo claro u oscuro de las barras nativas se
fija en el proceso *antes* de crear la primera ventana, y el fondo con el que se componen
las miniaturas con transparencia va grabado en la caché de disco. Repintar en caliente
dejaría media interfaz del modo anterior; reiniciar cuesta trescientas milésimas y no deja
nada a medias.

Para que reiniciar no cueste el sitio, el programa se relanza pasándose **la foto en la
que estaba el foco**, no la carpeta: al abrir se busca ese archivo, se selecciona y se
desplaza la rejilla hasta él. En una carpeta de cuatrocientas, volver al principio sería
peor que el propio cambio de color. Es el mismo camino que ya existía para abrir una foto
arrastrándola sobre la ventana, así que no añade un caso especial: sólo lo aprovecha.

Los colores se comprueban en las pruebas, no a ojo. Se mide la razón de contraste de la
WCAG sobre las cuatro parejas que de verdad se leen y se exige 4,5:1 al texto corriente y
3:1 al secundario. La prueba nació de un fallo real: el nombre de la carpeta seleccionada
se escribía con el color pensado para ir *sobre el acento*, que en un diseño oscuro es
casi negro y caía sobre un relleno casi negro. En pantalla se veía una fila vacía. La
misma prueba cazó después un distintivo RAW blanco sobre naranja claro, a 2,1:1.

Todo lo que se pinta mucho (rejilla, previa, metadatos) es **`Control` con `OnPaint`
propio y doble búfer**. Nada de un control por miniatura: 5 000 fotos = 5 000 handles de
ventana = muerte. La rejilla es virtual: sólo se pintan las filas visibles.

Controles nativos sólo donde salen gratis: `TreeView` (con carga perezosa y los iconos
del shell vía la *system image list*, coste de memoria cero) y `ToolStrip`.

**Pantalla completa**: doble clic o Intro sobre una miniatura expande la previa a toda la
ventana; `Esc` vuelve. Rueda = zoom, arrastrar = paneo, `1` = 100 %, `0` = ajustar.

---

## 8. Enviar a Camera Raw

Photoshop, al recibir un RAW en la línea de órdenes, lo abre **en Camera Raw**
automáticamente. No hace falta más truco que eso.

```
selección ──► trocear en lotes de <30 000 caracteres de línea de órdenes
                │
                ├─ lote 1: Process.Start(photoshop.exe, "f1" "f2" …)
                │            └─ WaitForInputIdle()   ← clave
                └─ lotes 2..n: Process.Start(…)      → Photoshop, que es de instancia
                                                        única, los enruta a la que ya está
```

El `WaitForInputIdle` del primer lote es el detalle que evita abrir **dos** Photoshops
cuando se mandan 80 ficheros y la aplicación aún no estaba arrancada.

**Detección automática** de Photoshop: registro
`HKLM\SOFTWARE\Adobe\Photoshop\<versión>\ApplicationPath` (y su vista de 32 bits), con
barrido de `%ProgramFiles%\Adobe\Adobe Photoshop *\Photoshop.exe` como respaldo. Se elige
la versión más alta.

Editores adicionales configurables con plantilla de argumentos y `{files}` como marcador
de posición, para Capture One, DxO, Affinity o lo que haga falta.

---

## 8 bis. Clasificar: estrellas y colores

Calificar es la única función que **escribe** algo, así que su diseño lo manda el riesgo,
no la comodidad.

### Dónde guardar

| Opción | Interoperable | Riesgo |
|---|---|---|
| Base de datos propia en `%APPDATA%` | ✗ nada | ninguno |
| Dentro de la foto (XMP incrustado) | ✓ | **modifica el original** |
| **Sidecar `.xmp` junto a la foto** | **✓** | acotable |

Se eligió el sidecar. El archivo del usuario tenía ya 1 378 sidecars de Camera Raw, de 8 KB
cada uno, con recortes, curvas y máscaras dentro: unas estrellas que no aparecieran en
Bridge habrían servido de poco, y estropear un revelado habría sido mucho peor que no
tener estrellas.

### Las cuatro precauciones al escribir

1. **Leer no toca XML.** Al listar una carpeta hay que mirar cientos de sidecars; se
   buscan los dos atributos por texto sobre los primeros 16 KB. Además va en segundo
   plano, después de pintar la rejilla.
2. **Escribir es quirúrgico.** Se carga el XML conservando espacios y se cambian sólo
   `xmp:Rating` y `xmp:Label`.
3. **Se verifica antes de sustituir.** El resultado se vuelve a analizar y se cuentan
   elementos y atributos *ajenos a esas dos propiedades*. Si el número no coincide
   exactamente con el del original, se aborta. Comprobado sobre un sidecar real: 141
   propiedades `crs:` antes, 141 después.
4. **La sustitución es atómica**, con temporal en la misma carpeta.

Un `.xmp` que no se pueda interpretar se deja intacto y se informa. Nunca se escribe
dentro de una foto.

### El problema de los colores

`xmp:Rating` es una propiedad estándar de XMP: la leen todos. `xmp:Label`, en cambio,
guarda **texto libre**, y cada programa lo traduce con su propia tabla. El Bridge del
usuario escribía `"Aprobado"` y `"Segundo"` — los nombres localizados en español — donde
digiKam espera `"Green"` y `"Yellow"`.

De ahí dos decisiones:

- **Al leer se acepta todo**: nombres de color en inglés y español, y nombres de etiqueta
  de Bridge en ambos idiomas. Ser generoso aquí no cuesta nada y hace que una fototeca ya
  clasificada se encienda sola la primera vez que se abre.
- **Al escribir se elige el dialecto** en Ajustes, con Bridge en español por omisión.

Y la paleta no es arbitraria: Adobe define cinco etiquetas y digiKam nueve, así que los
diez colores son **la unión de ambos conjuntos** —los nueve de digiKam más el morado de
Adobe—. Ningún color es inventado y todos tienen a dónde ir.

### Orden de escritura

La cola de escritura es **FIFO**, al contrario que la de miniaturas. Con LIFO, pulsar
`Ctrl+3` y acto seguido `Ctrl+4` habría dejado escrito en el sidecar el 3: el último
trabajo encolado se habría atendido primero. Es la clase de fallo que sólo aparece
usando el programa deprisa, que es justo como se usa al descartar una sesión.

---

## 8 ter. El balance de blancos de Camera Raw: por qué no

Merece quedar escrito, porque es la única cosa que se pidió y no se pudo hacer, y porque
la investigación descarta caminos que parecen prometedores.

**El problema.** Camera Raw revela desde los datos crudos del sensor. Aquí sólo hay la
vista previa JPEG que la cámara metió dentro del RAW. Curvas, recorte y blanco y negro se
reproducen exactamente sobre esa imagen; el balance de blancos no, porque se define contra
los multiplicadores del sensor y la matriz de color de la cámara, no contra una imagen ya
codificada en sRGB.

**Primer intento: aplicarlo como razón de iluminantes.** Calcular el color de la
temperatura de destino y el de una referencia, y aplicar el cociente. Resultado medido:
peor que no aplicar nada. Las fotos salían naranja fosforito.

**Segundo intento: `IWICDevelopRaw`.** Windows define esa interfaz justamente para esto,
con `SetWhitePointKelvin`. Se implementó con interoperabilidad COM escrita a mano, con
huecos en la tabla de funciones para los métodos que no se usan y una verificación previa
que interroga al códec antes de escribir nada. Resultado: el descodificador RAW que
distribuye Microsoft para Windows 11 **no implementa la interfaz** — el `QueryInterface`
falla limpiamente, tanto en ARW como en CR2. Camino cerrado, y no por un error propio.

**Tercer intento: LibRaw.** Revela de verdad desde el sensor y expone la matriz de color
de cada cámara, así que la conversión del manual es directa: temperatura → locus de Planck
→ XYZ → espacio de la cámara con la inversa de esa matriz → recíproco. Medido contra un
revelado real del usuario, con un sidecar de 1862 K sobre un negativo invertido con curva:

| multiplicadores | resultado |
|---|---|
| como se disparó — 1,49 / 1 / 2,85 | cian |
| 1 / respuesta — 0,33 / 1 / 4,12 | rojo |
| escalado por `pre_mul` — 0,88 / 1 / 5,54 | amarillo |
| relativo a luz de día — 0,51 / 1 / 12,04 | amarillo intenso |

Ninguno acierta. **La escala de temperatura de Adobe para un RAW no es un cuerpo negro
medido con la matriz del fabricante**: se define interpolando entre las dos matrices de
calibración de su perfil DNG, y a 1862 K —lejísimos de los iluminantes de referencia— las
dos escalas divergen mucho. Y el revelado de Adobe incluye además su perfil de cámara y su
tabla de aspecto.

**Conclusión.** Reproducirlo exigiría implementar la cadena de color del formato DNG
entera. Aplicar una conversión que se sabe equivocada es peor que no aplicar ninguna, así
que se usa el balance con el que se disparó y **el programa lo advierte en el rótulo**. Lo
que sí quedó de LibRaw es valioso: la exposición aplicada sobre datos lineales y una
imagen a la resolución que haga falta.

---

## 8 quater. Copiar, cortar y pegar

Un explorador en el que no se pueda mover un archivo no es un explorador. La decisión
aquí fue **cuánto escribir**, y la respuesta es: casi nada.

### El portapapeles son dos formatos, no uno

`CF_HDROP` lleva la lista de rutas. Un segundo formato con nombre, **`Preferred
DropEffect`**, lleva un número: 1 copiar, 2 mover. Sin él, todo lo que salga de aquí se
pega en el Explorador como copia, porque las rutas por sí solas no distinguen `Ctrl+C`
de `Ctrl+X`. Poniendo los dos, el intercambio funciona en los dos sentidos y con
cualquier programa: se corta aquí y se pega en el Explorador, o se copia en el
Explorador y se pega aquí.

Se pide copia **persistente** del portapapeles, para que lo copiado siga estando después
de cerrar SilverSurfer.

### El trabajo lo hace el shell

`SHFileOperation` en vez de `File.Copy`. No es por ahorrar cuatro líneas: es que el
shell trae hechas la barra de progreso con su botón de cancelar, el «ya existe:
¿reemplazar, omitir o conservar los dos?», el recorrido recursivo de las subcarpetas, la
elevación cuando el destino pide permisos de administrador y el deshacer que responde al
`Ctrl+Z` del Explorador. Reimplementar eso son varios cientos de líneas de diálogos
propios, peor resueltos y traducidos a mano; y el usuario ya conoce los del sistema.

La llamada bloquea al hilo de interfaz, pero no congela nada: el shell levanta su ventana
de progreso y bombea mensajes mientras copia. Es lo que hace el Explorador.

### Las dos decisiones que quedan de este lado

1. **El sidecar viaja con la foto**, la misma regla que al renombrar (§ 8 bis). Copiar
   cuatro negativos a otro disco y descubrir semanas después que las estrellas, las
   etiquetas y el revelado se quedaron en el de origen no tiene arreglo.
2. **Pegar en la carpeta de la que se copió es duplicar.** Ahí «ya existe» no es un
   conflicto que consultar sino justo lo que se ha pedido, así que se activa
   `FOF_RENAMEONCOLLISION` y el shell numera las copias él solo. Fuera de ese caso se
   deja preguntar, que es lo prudente.

Cortar no mueve nada hasta que se pega, así que las fotos cortadas se pintan **desvaídas**
en la rejilla: sin esa marca la orden no tendría ningún efecto visible y parecería que no
ha hecho nada.

---

## 9. Configuración

`%APPDATA%\SilverSurfer\settings.ini` — texto plano, legible, editable a mano.
Sin registro de Windows, sin JSON, sin XML. Un `.ini` de 20 líneas y un lector de 90.

Desinstalar = borrar el `.exe` y dos carpetas.

---

## 10. Rendimiento: objetivo y resultado

Objetivos fijados antes de escribir código, y lo que dio la medición sobre el archivo
fotográfico real del usuario (unidad de red, un solo hilo para las cifras por fichero):

| Métrica | Objetivo | Medido |
|---|---|---|
| Tamaño del `.exe` | < 1 MB | **181 KB** |
| Arranque a ventana visible (en frío) | < 400 ms | **288 ms** |
| Arranque (en caliente) | — | **57 ms** |
| RAM en reposo | < 50 MB | **44,8 MB** (28 MB privados) |
| RAM navegando 84 fotos | < 250 MB | **87 MB** |
| RAM procesando 1,7 GB de RAW seguidos | < 400 MB | **72 MB** |
| Miniatura de Sony ARW | < 40 ms | **21 ms** |
| Miniatura de Canon CR2 (previa de 5616 px) | < 80 ms | **58 ms** |
| Miniatura de DNG de iPhone | < 40 ms | **83 ms** ¹ |
| Miniatura de TIFF de 246 MB | — | **251 ms**, sin superar 36 MB de RAM |

¹ Por encima del objetivo: la previa embebida de los DNG de Apple es de 4032 px y se
decodifica entera. Es un coste que sólo se paga la primera vez, porque a partir de ahí
la sirve la caché de disco.

**Cómo se consigue cada cosa**

- Tamaño y arranque: sin dependencias empaquetadas, y `PresentationCore` (donde vive
  WIC) no se toca hasta la primera decodificación, así que la ventana aparece antes.
- Memoria: no hay un control por foto ni árbol visual; el LRU está acotado por bytes y
  las miniaturas residentes ocupan exactamente el tamaño de celda.
- Miniaturas: JPEG embebido en vez de revelado, más decodificación escalada por DCT.
- Listado: `DirectoryInfo.EnumerateFiles` rellena tamaño y fechas en la misma consulta
  al sistema de ficheros, sin volver a preguntar por cada elemento.
- Desplazamiento: se pinta sólo lo visible y `OnPaint` nunca se bloquea.

**Verificación**

`tests/FormatTests.cs` cubre 44 comprobaciones sin dependencias de terceros: contenedores
ARW, CR2, NEF, CR3 y RAF sintetizados byte a byte, EXIF dentro de APP1, ficheros
truncados y corruptos, troceado de la línea de órdenes al enviar 1 200 archivos, y orden
natural de nombres. Sobre ficheros reales se comprobó además que las 16 fotos verticales
de una muestra traían la vista previa **sin girar**, y que WIC nunca aplica por su cuenta
la etiqueta de orientación — las dos suposiciones de las que dependía §4 y §6.

---

## 11. Estructura de ficheros

```
SilverSurfer/
├── DESIGN.md            este documento
├── README.md            uso, atajos, notas
├── build.ps1            compilación (sin MSBuild, sin proyectos, sin NuGet)
├── build/
│   └── SilverSurfer.exe    el producto — 180 KB
├── tests/
│   └── FormatTests.cs   banco de pruebas de la capa Formats
├── tools/
│   ├── MakeIcon.cs      genera el .ico multitamaño durante la compilación
│   └── roslyn/          compilador de C# 8 vendorizado (no se distribuye)
└── src/
    ├── Program.cs                arranque y captura de errores
    ├── app.manifest              PerMonitorV2 · comctl32 v6 · rutas largas · UTF-8
    ├── Properties/AssemblyInfo.cs
    ├── Core/                     infraestructura, sin System.Drawing ni WinForms
    │   ├── AppPaths.cs           rutas de configuración y caché
    │   ├── IniFile.cs            lector/escritor .ini que conserva el orden
    │   ├── Settings.cs           ajustes tipados con rangos acotados
    │   ├── SortField.cs          criterio de ordenación
    │   ├── ExternalEditor.cs     descriptor de aplicación externa
    │   ├── EditorDiscovery.cs    detección de Photoshop y App Paths
    │   ├── EditorLauncher.cs     lanzamiento troceado por longitud de línea
    │   ├── ShellFileOperations.cs copiar y mover delegados en el shell
    │   ├── LruCache.cs           LRU genérico acotado por peso
    │   ├── WorkQueue.cs          pool LIFO con generaciones
    │   └── Log.cs                traza de errores a fichero
    ├── Formats/                  bytes puros, sin dependencias de imagen
    │   ├── FileTypes.cs          extensión → tipo
    │   ├── DataSource.cs         acceso aleatorio con ventana de 64 KB
    │   ├── TiffReader.cs         recorrido de IFDs
    │   ├── Jpeg.cs               marcadores, SOFn, APP1
    │   ├── Bmff.cs               cajas ISO-BMFF (CR3)
    │   ├── RawPreview.cs         extracción de la previa embebida
    │   ├── ExifData.cs           registro normalizado + formateo
    │   └── ExifParser.cs         TIFF/JPEG/CR3 → ExifData
    ├── Imaging/                  único lugar que toca WIC y GDI+
    │   ├── ImageLoader.cs        decodificación WIC escalada → Bitmap
    │   ├── Orientation.cs        transformación por etiqueta EXIF
    │   ├── IThumbnailTarget.cs   contrato del elemento cacheable
    │   ├── ThumbnailStore.cs     caché L2 en disco
    │   └── ThumbnailProvider.cs  caché L1 + orquestación asíncrona
    ├── Model/
    │   ├── MediaItem.cs          un fichero de la carpeta
    │   ├── FolderModel.cs        contenido inmutable, ordenado
    │   ├── NaturalComparer.cs    IMG_2 antes que IMG_10
    │   └── Selection.cs          selección con ancla y foco
    └── Ui/
        ├── Native.cs             P/Invoke: modo oscuro, iconos del shell, PPP
        ├── FileClipboard.cs      portapapeles de archivos, el del Explorador
        ├── Theme.cs              colores, métricas, fuentes, escalado
        ├── DarkRenderer.cs       tema oscuro para ToolStrip y menús
        ├── AppIcon.cs            dibujo del icono (única definición)
        ├── SplitterBar.cs        divisor arrastrable
        ├── ZoomSlider.cs         deslizador de tamaño
        ├── FolderTreeView.cs     árbol perezoso con iconos del sistema
        ├── ThumbnailGridView.cs  rejilla virtual
        ├── PreviewView.cs        visor con zoom y paneo
        ├── MetadataView.cs       lista de metadatos
        ├── SettingsDialog.cs     ajustes
        └── MainForm.cs           composición y órdenes
```

El compilador se vendoriza en `tools/roslyn` únicamente para poder escribir C# 8: el
`csc.exe` que Windows trae de serie se quedó en C# 5. **El ejecutable resultante es
idéntico en ambos casos** y no depende de nada de `tools/`. Si se borra esa carpeta,
`build.ps1` avisa y recurre al compilador del sistema.

---

## 12. Riesgos conocidos

| Riesgo | Mitigación |
|---|---|
| Un RAW exótico sin previa localizable | red de seguridad por barrido; luego WIC; luego marcador. Nunca excepción visible. |
| Fichero corrupto o truncado | todo el parseo valida rangos antes de leer; los fallos degradan a marcador |
| Carpeta en unidad de red lenta | listado y decodificación fuera del hilo de UI; la ventana nunca se congela |
| Doble rotación de la previa | la orientación se aplica **una** vez, desde el EXIF del contenedor; WIC no auto-rota |
| Perfiles de color | miniaturas ignoran el perfil (velocidad); la **previa grande sí gestiona color** (fidelidad) |
| `csc.exe` limitado a C# 5 | asumido; se escribe C# explícito |
