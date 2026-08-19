using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Text;
using SilverSurfer.Core;
using SilverSurfer.Formats;
using SilverSurfer.Ui;

namespace SilverSurfer.Tests
{
    /// <summary>
    /// Banco de pruebas de la capa <c>Formats</c>.
    ///
    /// No hay marco de pruebas ni dependencias: un ejecutable de consola que
    /// construye contenedores RAW sinteticos byte a byte y comprueba que el
    /// parseador extrae de cada uno la vista previa correcta.
    ///
    /// Los contenedores se fabrican aqui porque la logica que mas puede fallar
    /// —elegir la previa grande y no la miniatura— solo se ejerce con ficheros
    /// que tengan las dos, y eso se reproduce mejor sintetizandolo que buscando
    /// una camara de cada marca.
    ///
    ///   build.ps1 -Test              ejecuta las pruebas sinteticas
    ///   build.ps1 -Test "D:\Fotos"   ademas, extrae EXIF de una carpeta real
    /// </summary>
    internal static class FormatTests
    {
        private const int SmallWidth = 320, SmallHeight = 240;
        private const int LargeWidth = 1600, LargeHeight = 1067;

        private static int _passed, _failed;

        private static int Main(string[] args)
        {
            Console.WriteLine("SilverSurfer — pruebas de formato");
            Console.WriteLine(new string('-', 60));

            byte[] smallJpeg = MakeJpeg(SmallWidth, SmallHeight, Color.DarkSlateGray);
            byte[] largeJpeg = MakeJpeg(LargeWidth, LargeHeight, Color.SteelBlue);

            TestJpegHeaderParsing(largeJpeg);
            TestJpegWithExifSegment(largeJpeg);
            TestSonyArw(smallJpeg, largeJpeg);
            TestCanonCr2(smallJpeg, largeJpeg);
            TestNikonNef(smallJpeg, largeJpeg);
            TestCanonCr3(smallJpeg, largeJpeg);
            TestFujifilmRaf(largeJpeg);
            TestBruteForceFallback(smallJpeg, largeJpeg);
            TestCorruptInputIsSafe();
            TestEditorBatching();
            TestNaturalOrder();
            TestXmpRoundTrip();
            TestClassificationShortcuts();
            TestRotation(largeJpeg);
            TestRenaming(smallJpeg);
            TestFileClipboard(smallJpeg);
            TestDesigns();

            for (int i = 0; i < args.Length; i++)
            {
                if (args[i].StartsWith("xmp:", StringComparison.OrdinalIgnoreCase))
                {
                    TestXmpAgainstRealSidecar(args[i].Substring("xmp:".Length));
                    continue;
                }

                bool benchmark = args[i].StartsWith("decode:", StringComparison.OrdinalIgnoreCase);
                string folder = benchmark ? args[i].Substring("decode:".Length) : args[i];
                if (!Directory.Exists(folder)) continue;

                int limit = i + 1 < args.Length && int.TryParse(args[i + 1], out int n) ? n : 60;
                if (benchmark) BenchmarkDecoding(folder, limit);
                else ReportRealFolder(folder, limit);
            }

            Console.WriteLine(new string('-', 60));
            Console.WriteLine($"{_passed} correctas, {_failed} fallidas");
            return _failed == 0 ? 0 : 1;
        }

        // ============================================================== casos

        private static void TestJpegHeaderParsing(byte[] jpeg)
        {
            using (var source = new MemoryDataSource(jpeg))
            {
                Check("JPEG · firma SOI", Jpeg.HasSoi(source, 0));
                bool ok = Jpeg.TryGetDimensions(source, 0, jpeg.Length, out int w, out int h);
                Check("JPEG · dimensiones desde SOF", ok && w == LargeWidth && h == LargeHeight,
                      $"{w}x{h}");
                Check("JPEG · localiza el final",
                      Jpeg.FindEndOfImage(source, 2, jpeg.Length) == jpeg.Length);
            }
        }

        /// <summary>
        /// El camino de un JPEG normal de camara: el EXIF no esta al principio del
        /// fichero sino dentro del segmento APP1, y hay que saltar hasta el.
        /// </summary>
        private static void TestJpegWithExifSegment(byte[] jpeg)
        {
            var tiff = new TiffFile();

            var exif = new Ifd();
            exif.Rational(0x829A, 1, 125);
            exif.Rational(0x829D, 18, 10);
            exif.Short(0x8827, 1600);
            exif.Rational(0x920A, 35, 1);
            exif.Ascii(0xA434, "FE 35mm F1.8");
            int exifOffset = tiff.AppendIfd(exif);

            var ifd0 = new Ifd();
            ifd0.Ascii(0x010F, "FUJIFILM");
            ifd0.Ascii(0x0110, "X-T5");
            ifd0.Short(0x0112, 3);                  // girada 180 grados
            ifd0.Long(0x8769, (uint)exifOffset);
            tiff.SetFirstIfd(tiff.AppendIfd(ifd0));

            byte[] withExif = InsertApp1Exif(jpeg, tiff.ToArray());

            using (var source = new MemoryDataSource(withExif))
            {
                Check("JPEG+EXIF · localiza la cabecera TIFF en APP1",
                      Jpeg.FindExifTiffHeader(source, 0, withExif.Length) > 0);

                Check("JPEG+EXIF · las dimensiones siguen leyendose",
                      Jpeg.TryGetDimensions(source, 0, withExif.Length, out int w, out int h)
                      && w == LargeWidth && h == LargeHeight);

                ExifData data = ExifParser.Read(source);
                Check("JPEG+EXIF · camara", data.CameraText == "FUJIFILM X-T5", data.CameraText);
                Check("JPEG+EXIF · obturacion", data.ShutterText == "1/125 s", data.ShutterText);
                Check("JPEG+EXIF · objetivo", data.LensModel == "FE 35mm F1.8", data.LensModel);
                Check("JPEG+EXIF · ISO", data.Iso == 1600, data.IsoText);
                Check("JPEG+EXIF · orientacion", data.Orientation == 3, data.Orientation.ToString());
                Check("JPEG+EXIF · lectura rapida de orientacion",
                      ExifParser.ReadOrientation(source) == 3);
            }
        }

        /// <summary>Inserta un segmento APP1 "Exif" justo despues del SOI.</summary>
        private static byte[] InsertApp1Exif(byte[] jpeg, byte[] tiff)
        {
            byte[] signature = { (byte)'E', (byte)'x', (byte)'i', (byte)'f', 0, 0 };
            int segmentLength = 2 + signature.Length + tiff.Length;

            var result = new List<byte>(jpeg.Length + segmentLength + 4);
            result.Add(jpeg[0]);
            result.Add(jpeg[1]);                        // SOI
            result.Add(0xFF);
            result.Add(0xE1);                           // APP1
            result.Add((byte)(segmentLength >> 8));
            result.Add((byte)segmentLength);
            result.AddRange(signature);
            result.AddRange(tiff);
            for (int i = 2; i < jpeg.Length; i++) result.Add(jpeg[i]);
            return result.ToArray();
        }

        /// <summary>Sony: la previa grande cuelga de JPEGInterchangeFormat en el IFD0.</summary>
        private static void TestSonyArw(byte[] small, byte[] large)
        {
            var file = new TiffFile();
            int smallOffset = file.AppendBlob(small);
            int largeOffset = file.AppendBlob(large);

            var exif = new Ifd();
            exif.Rational(0x829A, 1, 250);          // ExposureTime
            exif.Rational(0x829D, 28, 10);          // FNumber
            exif.Short(0x8827, 400);                // ISO
            exif.Rational(0x920A, 55, 1);           // FocalLength
            exif.Long(0xA002, 6000);                // PixelXDimension
            exif.Long(0xA003, 4000);                // PixelYDimension
            exif.Ascii(0x9003, "2026:08:16 11:32:45");
            int exifOffset = file.AppendIfd(exif);

            var ifd0 = new Ifd();
            ifd0.Ascii(0x010F, "SONY");
            ifd0.Ascii(0x0110, "ILCE-7RM5");
            ifd0.Short(0x0112, 6);                  // orientacion: 90 grados
            ifd0.Long(0x0201, (uint)largeOffset);   // previa grande
            ifd0.Long(0x0202, (uint)large.Length);
            ifd0.Long(0x8769, (uint)exifOffset);
            file.SetFirstIfd(file.AppendIfd(ifd0));

            // Una miniatura suelta que no debe ganar.
            _ = smallOffset;

            using (var source = new MemoryDataSource(file.ToArray()))
            {
                PreviewLocation preview = RawPreview.Find(source);
                Check("ARW · encuentra la previa grande",
                      preview != null && preview.Width == LargeWidth && preview.Height == LargeHeight,
                      Describe(preview));

                ExifData exifData = ExifParser.Read(source);
                Check("ARW · camara", exifData.CameraText == "SONY ILCE-7RM5", exifData.CameraText);
                Check("ARW · obturacion", exifData.ShutterText == "1/250 s", exifData.ShutterText);
                Check("ARW · abertura", exifData.ApertureText == "f/2,8" || exifData.ApertureText == "f/2.8",
                      exifData.ApertureText);
                Check("ARW · ISO", exifData.Iso == 400, exifData.IsoText);
                Check("ARW · orientacion", exifData.Orientation == 6, exifData.Orientation.ToString());
                Check("ARW · dimensiones", exifData.PixelWidth == 6000 && exifData.PixelHeight == 4000,
                      $"{exifData.PixelWidth}x{exifData.PixelHeight}");
                Check("ARW · fecha de toma",
                      exifData.DateTaken.HasValue && exifData.DateTaken.Value.Year == 2026,
                      exifData.DateTaken.ToString());
            }
        }

        /// <summary>Canon CR2: la previa va como tira unica con Compression = 6.</summary>
        private static void TestCanonCr2(byte[] small, byte[] large)
        {
            var file = new TiffFile();
            int smallOffset = file.AppendBlob(small);
            int largeOffset = file.AppendBlob(large);

            var ifd0 = new Ifd();
            ifd0.Ascii(0x010F, "Canon");
            ifd0.Ascii(0x0110, "Canon EOS 5D Mark IV");
            ifd0.Short(0x0103, 6);                     // Compression = JPEG
            ifd0.Long(0x0111, (uint)largeOffset);      // StripOffsets
            ifd0.Long(0x0117, (uint)large.Length);     // StripByteCounts
            file.SetFirstIfd(file.AppendIfd(ifd0));

            _ = smallOffset;

            using (var source = new MemoryDataSource(file.ToArray()))
            {
                PreviewLocation preview = RawPreview.Find(source);
                Check("CR2 · previa por tira JPEG",
                      preview != null && preview.Width == LargeWidth, Describe(preview));
                Check("CR2 · camara", ExifParser.Read(source).CameraText == "Canon EOS 5D Mark IV");
            }

            TestCanonCr2IgnoresLosslessSensorFrame(large);
        }

        /// <summary>
        /// El caso del Canon 350D, y de cualquier cámara cuya previa incrustada sea
        /// más pequeña que su propio negativo.
        ///
        /// CR2 guarda los datos del sensor como JPEG <b>sin pérdida</b> (SOF3). Es un
        /// JPEG bien formado, con dimensiones declaradas, y suele ser el bloque más
        /// grande del fichero — así que un selector que se quede con «la imagen más
        /// grande» elige el negativo y le entrega al descodificador algo que no sabe
        /// pintar. En pantalla: celda en blanco.
        ///
        /// Aquí el señuelo sin pérdida es <b>cuatro veces mayor</b> que la previa
        /// buena. Si vuelve a ganar, esta prueba lo dice.
        /// </summary>
        private static void TestCanonCr2IgnoresLosslessSensorFrame(byte[] large)
        {
            byte[] sensor = MakeLosslessFrame(LargeWidth * 2, LargeHeight * 2, large.Length * 3);

            var file = new TiffFile();
            int previewOffset = file.AppendBlob(large);
            int sensorOffset = file.AppendBlob(sensor);

            var sub = new Ifd();
            sub.Short(0x0103, 6);
            sub.Long(0x0111, (uint)sensorOffset);
            sub.Long(0x0117, (uint)sensor.Length);
            int subOffset = file.AppendIfd(sub);

            var ifd0 = new Ifd();
            ifd0.Ascii(0x010F, "Canon");
            ifd0.Ascii(0x0110, "Canon EOS 350D DIGITAL");
            ifd0.Short(0x0103, 6);
            ifd0.Long(0x0111, (uint)previewOffset);
            ifd0.Long(0x0117, (uint)large.Length);
            ifd0.Long(0x014A, (uint)subOffset);
            file.SetFirstIfd(file.AppendIfd(ifd0));

            using (var source = new MemoryDataSource(file.ToArray()))
            {
                PreviewLocation preview = RawPreview.Find(source);
                Check("CR2 · descarta el negativo sin pérdida y coge la previa",
                      preview != null && preview.Width == LargeWidth, Describe(preview));
            }

            using (var source = new MemoryDataSource(sensor))
            {
                Check("CR2 · un marco SOF3 no cuenta como imagen legible",
                      !Jpeg.TryGetDimensions(source, 0, sensor.Length, out _, out _));
            }
        }

        /// <summary>
        /// Un marco JPEG sin pérdida (SOF3) del tamaño pedido. No hace falta que sea
        /// descodificable: lo que se prueba es justo que se rechace antes de intentarlo.
        /// </summary>
        private static byte[] MakeLosslessFrame(int width, int height, int totalBytes)
        {
            var bytes = new List<byte>(totalBytes);

            bytes.AddRange(new byte[] { 0xFF, 0xD8 });                  // SOI

            // SOF3: precisión, alto, ancho, dos componentes con su muestreo y tabla.
            bytes.AddRange(new byte[] { 0xFF, 0xC3, 0x00, 0x0E, 0x08 });
            bytes.Add((byte)(height >> 8)); bytes.Add((byte)height);
            bytes.Add((byte)(width >> 8)); bytes.Add((byte)width);
            bytes.AddRange(new byte[] { 0x02, 0x01, 0x11, 0x00, 0x02, 0x11, 0x00 });

            bytes.AddRange(new byte[] { 0xFF, 0xDA, 0x00, 0x0A, 0x02,   // SOS
                                        0x01, 0x00, 0x02, 0x00, 0x00, 0x00, 0x00 });

            // Relleno a ceros: ningún FF que pueda parecer un marcador o un fin.
            while (bytes.Count < totalBytes - 2) bytes.Add(0x00);

            bytes.AddRange(new byte[] { 0xFF, 0xD9 });                  // EOI
            return bytes.ToArray();
        }

        /// <summary>
        /// Nikon: el IFD0 lleva una miniatura pequena y la previa buena esta en un
        /// SubIFD. Es el caso que castiga quedarse con el primer JPEG que aparece.
        /// </summary>
        private static void TestNikonNef(byte[] small, byte[] large)
        {
            var file = new TiffFile();
            int smallOffset = file.AppendBlob(small);
            int largeOffset = file.AppendBlob(large);

            var sub = new Ifd();
            sub.Long(0x00FE, 1);                       // NewSubfileType = reducida
            sub.Short(0x0103, 6);
            sub.Long(0x0111, (uint)largeOffset);
            sub.Long(0x0117, (uint)large.Length);
            int subOffset = file.AppendIfd(sub);

            var ifd0 = new Ifd();
            ifd0.Ascii(0x010F, "NIKON CORPORATION");
            ifd0.Ascii(0x0110, "NIKON Z 8");
            ifd0.Short(0x0103, 6);
            ifd0.Long(0x0111, (uint)smallOffset);      // miniatura en el IFD0
            ifd0.Long(0x0117, (uint)small.Length);
            ifd0.Long(0x014A, (uint)subOffset);        // SubIFDs
            file.SetFirstIfd(file.AppendIfd(ifd0));

            using (var source = new MemoryDataSource(file.ToArray()))
            {
                PreviewLocation preview = RawPreview.Find(source);
                Check("NEF · elige el SubIFD y no la miniatura",
                      preview != null && preview.Width == LargeWidth, Describe(preview));
                Check("NEF · camara",
                      ExifParser.Read(source).CameraText == "NIKON CORPORATION NIKON Z 8");
            }
        }

        /// <summary>
        /// Canon CR3: contenedor ISO-BMFF. Se comprueba que gana el JPEG a
        /// resolucion completa del 'mdat' frente al PRVW reducido.
        /// </summary>
        private static void TestCanonCr3(byte[] small, byte[] large)
        {
            byte[] cr3 = Cr3Builder.Build(previewJpeg: small, fullJpeg: large);

            using (var source = new MemoryDataSource(cr3))
            {
                Check("CR3 · se reconoce el contenedor", Bmff.IsCanonCr3(source));

                PreviewLocation preview = RawPreview.Find(source);
                Check("CR3 · prefiere el JPEG completo del mdat",
                      preview != null && preview.Width == LargeWidth, Describe(preview));

                ExifData exif = ExifParser.Read(source);
                Check("CR3 · camara desde CMT1", exif.CameraText == "Canon EOS R5", exif.CameraText);
                Check("CR3 · exposicion desde CMT2", exif.ShutterText == "1/500 s", exif.ShutterText);
                Check("CR3 · orientacion desde CMT1", exif.Orientation == 8, exif.Orientation.ToString());
            }
        }

        private static void TestFujifilmRaf(byte[] large)
        {
            var buffer = new List<byte>();
            foreach (char c in "FUJIFILMCCD-RAW 0201FF383501") buffer.Add((byte)c);
            while (buffer.Count < 92) buffer.Add(0);

            int jpegOffset = buffer.Count;
            buffer.AddRange(large);

            byte[] raf = buffer.ToArray();
            WriteUInt32BigEndian(raf, 84, (uint)jpegOffset);
            WriteUInt32BigEndian(raf, 88, (uint)large.Length);

            using (var source = new MemoryDataSource(raf))
            {
                PreviewLocation preview = RawPreview.Find(source);
                Check("RAF · previa por cabecera fija",
                      preview != null && preview.Width == LargeWidth, Describe(preview));
            }
        }

        /// <summary>Un contenedor que no reconocemos debe salvarse por el barrido bruto.</summary>
        private static void TestBruteForceFallback(byte[] small, byte[] large)
        {
            var buffer = new List<byte>();
            foreach (char c in "FORMATO-INVENTADO-V1") buffer.Add((byte)c);
            while (buffer.Count < 256) buffer.Add(0xAB);
            buffer.AddRange(small);
            buffer.AddRange(new byte[64]);
            buffer.AddRange(large);

            using (var source = new MemoryDataSource(buffer.ToArray()))
            {
                PreviewLocation preview = RawPreview.Find(source);
                Check("Desconocido · barrido bruto encuentra el mayor",
                      preview != null && preview.Width == LargeWidth, Describe(preview));
            }
        }

        /// <summary>Ficheros rotos: la unica exigencia es que no lancen.</summary>
        private static void TestCorruptInputIsSafe()
        {
            var cases = new Dictionary<string, byte[]>
            {
                { "vacio",              new byte[0] },
                { "un byte",            new byte[] { 0x49 } },
                { "cabecera TIFF sola", new byte[] { 0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00 } },
                { "TIFF truncado",      new byte[] { 0x49, 0x49, 0x2A, 0x00, 0x08, 0x00, 0x00, 0x00, 0xFF, 0xFF } },
                { "ruido",              MakeNoise(4096) },
            };

            foreach (KeyValuePair<string, byte[]> entry in cases)
            {
                bool safe = true;
                try
                {
                    using (var source = new MemoryDataSource(entry.Value))
                    {
                        RawPreview.Find(source);
                        ExifParser.Read(source);
                        ExifParser.ReadOrientation(source);
                    }
                }
                catch (Exception ex)
                {
                    safe = false;
                    Console.WriteLine("      " + ex);
                }
                Check($"Robustez · {entry.Key} no lanza", safe);
            }
        }

        /// <summary>
        /// El troceado por longitud de linea de ordenes.
        ///
        /// Es el punto donde una seleccion grande puede perder archivos en silencio:
        /// el usuario manda ciento veinte RAW a Photoshop, aparecen ciento diez, y
        /// no hay ningun mensaje de error. Se comprueba que cada ruta aparezca
        /// exactamente una vez y que ningun lote se pase del limite.
        /// </summary>
        private static void TestEditorBatching()
        {
            // Mil doscientas rutas largas superan de sobra los 30 000 caracteres y
            // obligan a trocear en tres o cuatro invocaciones.
            var files = new List<string>();
            for (int i = 0; i < 1200; i++)
                files.Add($@"E:\FOTOS\01. Proyectos\Sesión con nombre bastante largo\_MG_{i:D5}.CR2");

            var photoshop = new ExternalEditor("Photoshop", @"C:\Archivos\Photoshop.exe", string.Empty);
            List<string> batches = new List<string>(
                EditorLauncher.BuildInvocations(photoshop, files, oneAtATime: false));

            Check("Envío · se generan varios lotes", batches.Count > 1, batches.Count.ToString());

            bool withinLimit = true;
            foreach (string batch in batches)
                if (batch.Length > 30000) withinLimit = false;
            Check("Envío · ningún lote supera el límite de la línea de órdenes", withinLimit);

            int found = 0;
            foreach (string file in files)
            {
                int occurrences = 0;
                foreach (string batch in batches)
                    if (batch.IndexOf("\"" + file + "\"", StringComparison.Ordinal) >= 0) occurrences++;
                if (occurrences == 1) found++;
            }
            Check("Envío · no se pierde ni se duplica ningún archivo", found == files.Count,
                  $"{found}/{files.Count}");

            // Plantilla con marcador de posición.
            var withTemplate = new ExternalEditor("Otro", @"C:\app.exe", "--open {files} --readonly");
            var templated = new List<string>(
                EditorLauncher.BuildInvocations(withTemplate, new List<string> { @"C:\a.arw" }, false));
            Check("Envío · {files} se sustituye en su sitio",
                  templated.Count == 1 && templated[0] == "--open \"C:\\a.arw\" --readonly",
                  templated.Count > 0 ? templated[0] : "(vacío)");

            // Aplicaciones que solo aceptan un archivo por invocación.
            var single = new ExternalEditor("Uno", @"C:\app.exe", "-f {file}");
            var perFile = new List<string>(EditorLauncher.BuildInvocations(
                single, new List<string> { @"C:\a.arw", @"C:\b.arw" }, oneAtATime: true));
            Check("Envío · {file} lanza una invocación por archivo", perFile.Count == 2,
                  perFile.Count.ToString());

            // Sin plantilla, las rutas se añaden al final: lo que espera Photoshop.
            var one = new List<string>(EditorLauncher.BuildInvocations(
                photoshop, new List<string> { @"C:\x.cr2" }, false));
            Check("Envío · sin plantilla las rutas van al final, entrecomilladas",
                  one.Count == 1 && one[0] == "\"C:\\x.cr2\"", one.Count > 0 ? one[0] : "(vacío)");
        }

        /// <summary>Orden natural: una carpeta numerada no debe salir desordenada.</summary>
        private static void TestNaturalOrder()
        {
            var names = new List<string>
            {
                "IMG_10.ARW", "IMG_2.ARW", "IMG_1.ARW", "IMG_20.ARW",
                "IMG_003.ARW", "img_3.arw", "DSC_100.NEF", "DSC_99.NEF"
            };
            names.Sort(Model.NaturalComparer.Instance);

            Check("Orden · IMG_2 va antes que IMG_10",
                  names.IndexOf("IMG_2.ARW") < names.IndexOf("IMG_10.ARW"));
            Check("Orden · DSC_99 va antes que DSC_100",
                  names.IndexOf("DSC_99.NEF") < names.IndexOf("DSC_100.NEF"));
            Check("Orden · los ceros a la izquierda no alteran el valor",
                  Math.Abs(names.IndexOf("IMG_003.ARW") - names.IndexOf("img_3.arw")) == 1);
        }

        /// <summary>
        /// Reconocimiento de los atajos de clasificación.
        ///
        /// La trampa está en que <c>Control+Mayús+1</c> también contiene
        /// <c>Control</c>: si la comprobación fuese «¿lleva Control?» en vez de
        /// «¿lleva exactamente Control?», etiquetar de verde pondría además una
        /// estrella. Por eso se comparan los modificadores completos.
        /// </summary>
        private static void TestClassificationShortcuts()
        {
            const System.Windows.Forms.Keys Ctrl = System.Windows.Forms.Keys.Control;
            const System.Windows.Forms.Keys Shift = System.Windows.Forms.Keys.Shift;

            Check("Atajos · Ctrl+3 son tres estrellas",
                  Ui.MainForm.TryDigit(Ctrl | System.Windows.Forms.Keys.D3, Ctrl, out int stars) && stars == 3);

            Check("Atajos · Ctrl+0 quita las estrellas",
                  Ui.MainForm.TryDigit(Ctrl | System.Windows.Forms.Keys.D0, Ctrl, out int none) && none == 0);

            Check("Atajos · Ctrl+Mayús+1 NO cuenta como Ctrl+1",
                  !Ui.MainForm.TryDigit(Ctrl | Shift | System.Windows.Forms.Keys.D1, Ctrl, out _));

            Check("Atajos · Ctrl+Mayús+1 es la etiqueta uno",
                  Ui.MainForm.TryDigit(Ctrl | Shift | System.Windows.Forms.Keys.D1, Ctrl | Shift, out int label)
                  && label == 1);

            Check("Atajos · Ctrl+Mayús+0 es la etiqueta diez",
                  Ui.MainForm.TryDigit(Ctrl | Shift | System.Windows.Forms.Keys.D0, Ctrl | Shift, out int tenth)
                  && tenth == 0);

            Check("Atajos · el teclado numérico vale igual",
                  Ui.MainForm.TryDigit(Ctrl | System.Windows.Forms.Keys.NumPad4, Ctrl, out int numpad) && numpad == 4);

            Check("Atajos · un dígito suelto no clasifica",
                  !Ui.MainForm.TryDigit(System.Windows.Forms.Keys.D5, Ctrl, out _));

            Check("Atajos · Alt+Ctrl+2 tampoco",
                  !Ui.MainForm.TryDigit(Ctrl | System.Windows.Forms.Keys.Alt | System.Windows.Forms.Keys.D2,
                                        Ctrl, out _));

            // El orden de escritura del sidecar: si fuese LIFO, calificar deprisa
            // dejaría en disco el valor viejo.
            var ordered = new List<int>();
            using (var fifo = new WorkQueue("test-fifo", 1, lastInFirstOut: false))
            {
                var done = new System.Threading.ManualResetEventSlim();
                for (int i = 1; i <= 20; i++)
                {
                    int value = i;
                    fifo.Submit(null, fifo.Generation, () =>
                    {
                        lock (ordered) { ordered.Add(value); if (ordered.Count == 20) done.Set(); }
                    });
                }
                done.Wait(5000);
            }

            bool inOrder = ordered.Count == 20;
            for (int i = 0; inOrder && i < ordered.Count; i++)
                if (ordered[i] != i + 1) inOrder = false;
            Check("Atajos · las calificaciones se guardan en el orden en que se pulsan", inOrder,
                  string.Join(",", ordered.ConvertAll(v => v.ToString())));

            // Coherencia del conjunto de colores.
            Check("Colores · hay exactamente diez", ColorLabels.Count == 10);
            bool allNamed = true;
            for (int i = 1; i <= ColorLabels.Count; i++)
                if (string.IsNullOrEmpty(ColorLabels.Meaning(i)) ||
                    string.IsNullOrEmpty(ColorLabels.ToXmp(i, LabelNaming.ColorNames))) allNamed = false;
            Check("Colores · todos tienen nombre y significado", allNamed);
            Check("Colores · los cinco primeros viajan a Adobe",
                  ColorLabels.TravelsToAdobe(5) && !ColorLabels.TravelsToAdobe(6));
        }

        /// <summary>
        /// Renombrar. Lo que de verdad se vigila es que <b>el sidecar viaje con la
        /// foto</b>: un .xmp huérfano se lleva por delante estrellas, etiquetas y el
        /// revelado entero, y nadie se entera hasta semanas después.
        /// </summary>
        private static void TestRenaming(byte[] jpeg)
        {
            string folder = Path.Combine(Path.GetTempPath(), "silversurfer-rename-test");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);

            try
            {
                // --- validación ---
                Check("Renombrar · rechaza el nombre vacío", !Renamer.Validate("   ", out _));
                Check("Renombrar · rechaza caracteres prohibidos", !Renamer.Validate("a/b.jpg", out _));
                Check("Renombrar · rechaza el punto final", !Renamer.Validate("foto.", out _));
                Check("Renombrar · acepta un nombre normal", Renamer.Validate("Carrete 12 - 004.ARW", out _));

                // --- negativo con sidecar ---
                string raw = Path.Combine(folder, "DSC00042.ARW");
                string sidecar = Path.Combine(folder, "DSC00042.xmp");
                File.WriteAllBytes(raw, jpeg);
                File.WriteAllText(sidecar, SampleSidecar(), new UTF8Encoding(false));

                bool renamed = Renamer.RenameFile(raw, "Boda-001.ARW", isRaw: true,
                                                  out string newPath, out string error);
                Check("Renombrar · mueve el negativo", renamed && File.Exists(newPath), error);
                Check("Renombrar · el sidecar lo sigue",
                      File.Exists(Path.Combine(folder, "Boda-001.xmp")) &&
                      !File.Exists(sidecar));
                Check("Renombrar · el sidecar conserva el revelado",
                      File.ReadAllText(Path.Combine(folder, "Boda-001.xmp"))
                          .Contains("crs:Exposure2012=\"+0.45\""));
                Check("Renombrar · la calificación sigue accesible con el nombre nuevo",
                      XmpSidecar.TryRead(newPath, out int rating, out _) && rating == 2);

                // --- JPEG con sidecar de extensión añadida ---
                string photo = Path.Combine(folder, "IMG_1.jpg");
                File.WriteAllBytes(photo, jpeg);
                File.WriteAllText(photo + ".xmp", SampleSidecar(), new UTF8Encoding(false));

                Renamer.RenameFile(photo, "Retrato.jpg", isRaw: false, out string newPhoto, out _);
                Check("Renombrar · el sidecar de un JPEG también sigue",
                      File.Exists(newPhoto + ".xmp") && !File.Exists(photo + ".xmp"));

                // --- colisión: no se pisa nada ---
                string other = Path.Combine(folder, "Ocupado.jpg");
                File.WriteAllBytes(other, jpeg);
                long otherLength = new FileInfo(other).Length;

                Check("Renombrar · no pisa un archivo existente",
                      !Renamer.RenameFile(newPhoto, "Ocupado.jpg", false, out _, out string clash));
                Check("Renombrar · y el existente queda intacto",
                      new FileInfo(other).Length == otherLength && File.Exists(newPhoto));

                // --- si el sidecar no puede seguir, no se renombra nada ---
                string paired = Path.Combine(folder, "Par.ARW");
                File.WriteAllBytes(paired, jpeg);
                File.WriteAllText(Path.Combine(folder, "Par.xmp"), SampleSidecar(), new UTF8Encoding(false));
                File.WriteAllText(Path.Combine(folder, "Destino.xmp"), "estorbo");

                bool blocked = !Renamer.RenameFile(paired, "Destino.ARW", true, out _, out _);
                Check("Renombrar · si el sidecar no puede seguir, se cancela", blocked);
                Check("Renombrar · y la foto se queda donde estaba",
                      File.Exists(paired) && File.Exists(Path.Combine(folder, "Par.xmp")));

                // --- carpetas ---
                string sub = Path.Combine(folder, "Sesión vieja");
                Directory.CreateDirectory(sub);
                File.WriteAllBytes(Path.Combine(sub, "a.jpg"), jpeg);

                bool folderRenamed = Renamer.RenameFolder(sub, "Sesión nueva", out string newFolder, out string folderError);
                Check("Renombrar · carpeta", folderRenamed && Directory.Exists(newFolder), folderError);
                Check("Renombrar · el contenido de la carpeta sigue ahí",
                      File.Exists(Path.Combine(newFolder, "a.jpg")));
            }
            finally
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
            }
        }

        /// <summary>
        /// Portapapeles de archivos: lo que se copia y cómo se le da al shell.
        ///
        /// Las dos cosas que pueden salir mal en silencio. Una, que el sidecar se
        /// quede atrás: se copian cuatro RAW a otro disco y las estrellas, las
        /// etiquetas y el revelado no viajan con ellos. La otra, la lista de rutas
        /// que espera <c>SHFileOperation</c>, que va separada por ceros y rematada
        /// por otro: si falta el remate, el shell sigue leyendo memoria que no es
        /// suya y copia de más o falla sin explicación.
        /// </summary>
        private static void TestFileClipboard(byte[] jpeg)
        {
            // --- la lista de rutas del shell ---
            string packed = ShellFileOperations.PackPaths(new[] { @"C:\a.arw", @"C:\b.arw" });
            Check("Portapapeles · las rutas van separadas por un cero",
                  packed == "C:\\a.arw\0C:\\b.arw\0\0", packed.Replace("\0", "<0>"));

            Check("Portapapeles · una sola ruta también acaba en doble cero",
                  ShellFileOperations.PackPaths(new[] { @"C:\a.arw" }) == "C:\\a.arw\0\0");

            Check("Portapapeles · las rutas vacías no cuentan",
                  ShellFileOperations.PackPaths(new[] { @"C:\a.arw", "", null }) == "C:\\a.arw\0\0");

            // --- el sidecar viaja con la foto ---
            string folder = Path.Combine(Path.GetTempPath(), "silversurfer-clipboard-test");
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            Directory.CreateDirectory(folder);

            try
            {
                string raw = Path.Combine(folder, "DSC00042.ARW");     // sidecar a la de Adobe
                string photo = Path.Combine(folder, "IMG_1.jpg");      // sidecar de extensión añadida
                string bare = Path.Combine(folder, "IMG_2.jpg");       // sin sidecar

                foreach (string file in new[] { raw, photo, bare }) File.WriteAllBytes(file, jpeg);
                File.WriteAllText(Path.ChangeExtension(raw, ".xmp"), SampleSidecar(), new UTF8Encoding(false));
                File.WriteAllText(photo + ".xmp", SampleSidecar(), new UTF8Encoding(false));

                List<string> all = Ui.FileClipboard.WithSidecars(new[] { raw, photo, bare });

                Check("Portapapeles · van las tres fotos y los dos sidecars", all.Count == 5,
                      all.Count.ToString());
                Check("Portapapeles · el sidecar del negativo va detrás de él",
                      all.IndexOf(Path.ChangeExtension(raw, ".xmp")) == all.IndexOf(raw) + 1);
                Check("Portapapeles · el sidecar del JPEG también",
                      all.IndexOf(photo + ".xmp") == all.IndexOf(photo) + 1);
                Check("Portapapeles · la foto sin sidecar va sola",
                      all.Contains(bare) && !all.Contains(bare + ".xmp"));

                Check("Portapapeles · una foto repetida no se copia dos veces",
                      Ui.FileClipboard.WithSidecars(new[] { raw, raw }).Count == 2);
            }
            finally
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
            }
        }

        /// <summary>
        /// Girar: la aritmética de la etiqueta EXIF y la reescritura del archivo.
        ///
        /// Lo que se vigila es que <b>el archivo no se rompa</b>: girar un JPEG
        /// reescribe dos bytes dentro de la foto del usuario, así que se comprueba
        /// que la longitud no cambia, que los píxeles siguen siendo los mismos y que
        /// el resto del EXIF sobrevive intacto.
        /// </summary>
        private static void TestRotation(byte[] jpeg)
        {
            // --- aritmética ---
            Check("Girar · cuatro veces a la derecha vuelve al principio",
                  Rotation.RotateRight(Rotation.RotateRight(Rotation.RotateRight(Rotation.RotateRight(1)))) == 1);

            Check("Girar · derecha e izquierda se cancelan",
                  Rotation.RotateLeft(Rotation.RotateRight(6)) == 6);

            Check("Girar · el ciclo sin espejo es 1-6-3-8",
                  Rotation.RotateRight(1) == 6 && Rotation.RotateRight(6) == 3 &&
                  Rotation.RotateRight(3) == 8 && Rotation.RotateRight(8) == 1);

            Check("Girar · el ciclo con espejo es 2-7-4-5",
                  Rotation.RotateRight(2) == 7 && Rotation.RotateRight(7) == 4 &&
                  Rotation.RotateRight(4) == 5 && Rotation.RotateRight(5) == 2);

            bool reversible = true;
            for (int orientation = 1; orientation <= 8; orientation++)
                if (Rotation.RotateLeft(Rotation.RotateRight(orientation)) != orientation) reversible = false;
            Check("Girar · las ocho orientaciones son reversibles", reversible);

            // --- escritura sobre un JPEG real ---
            string folder = Path.Combine(Path.GetTempPath(), "silversurfer-rotate-test");
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, "prueba.jpg");

            try
            {
                var tiff = new TiffFile();
                var ifd = new Ifd();
                ifd.Ascii(0x010F, "SONY");
                ifd.Ascii(0x0110, "ILCE-7M3");
                ifd.Short(0x0112, 1);                   // orientación
                ifd.Ascii(0x0131, "SilverSurfer");
                tiff.SetFirstIfd(tiff.AppendIfd(ifd));

                File.WriteAllBytes(path, InsertApp1Exif(jpeg, tiff.ToArray()));

                long lengthBefore = new FileInfo(path).Length;
                byte[] before = File.ReadAllBytes(path);

                Check("Girar · dónde se guarda un JPEG",
                      OrientationStore.StorageFor(path) == OrientationStore.Storage.Exif);
                Check("Girar · dónde se guarda un negativo",
                      OrientationStore.StorageFor(Path.Combine(folder, "x.arw")) == OrientationStore.Storage.Sidecar);
                Check("Girar · un PNG no tiene dónde",
                      OrientationStore.StorageFor(Path.Combine(folder, "x.png")) == OrientationStore.Storage.None);

                Check("Girar · lee la orientación inicial", OrientationStore.Read(path) == 1);

                bool written = OrientationStore.Write(path, 6, out string error);
                Check("Girar · escribe sin errores", written, error);
                Check("Girar · la orientación se relee", OrientationStore.Read(path) == 6);

                byte[] after = File.ReadAllBytes(path);
                Check("Girar · el archivo no cambia de tamaño", after.Length == lengthBefore,
                      $"{lengthBefore} → {after.Length}");

                int differences = 0;
                for (int i = 0; i < after.Length; i++) if (after[i] != before[i]) differences++;
                Check("Girar · sólo cambian los dos bytes de la etiqueta", differences <= 2,
                      $"{differences} bytes distintos");

                using (var source = new FileDataSource(path))
                {
                    ExifData exif = ExifParser.Read(source);
                    Check("Girar · el resto del EXIF sobrevive",
                          exif.CameraText == "SONY ILCE-7M3" && exif.Software == "SilverSurfer");

                    Check("Girar · la imagen sigue siendo decodificable",
                          Jpeg.TryGetDimensions(source, 0, after.Length, out int w, out int h) &&
                          w == LargeWidth && h == LargeHeight);
                }

                // Un archivo sin la etiqueta no se toca: no se inventa dónde ponerla.
                string bare = Path.Combine(folder, "sin-exif.jpg");
                File.WriteAllBytes(bare, jpeg);
                long bareLength = new FileInfo(bare).Length;

                Check("Girar · sin etiqueta de orientación se rechaza",
                      !OrientationStore.Write(bare, 6, out _));
                Check("Girar · y el archivo queda intacto", new FileInfo(bare).Length == bareLength);
            }
            finally
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
            }
        }

        /// <summary>
        /// Ida y vuelta de calificación y etiqueta sobre un sidecar que imita el que
        /// escribe Camera Raw, con ajustes de revelado dentro.
        ///
        /// Lo que de verdad se comprueba no es que la estrella se guarde: es que
        /// <b>los ajustes de revelado sigan ahí</b> después de guardarla.
        /// </summary>
        private static void TestXmpRoundTrip()
        {
            string folder = Path.Combine(Path.GetTempPath(), "SilverSurfer-xmp-test");
            Directory.CreateDirectory(folder);

            string image = Path.Combine(folder, "_MG_0001.CR2");
            string sidecar = Path.Combine(folder, "_MG_0001.xmp");
            File.WriteAllText(sidecar, SampleSidecar(), new UTF8Encoding(false));

            try
            {
                Check("XMP · lee la calificación que ya había",
                      XmpSidecar.TryRead(image, out int rating0, out int label0) && rating0 == 2 && label0 == 1,
                      $"rating={rating0} label={label0}");

                // Escribir cinco estrellas y etiqueta roja.
                bool written = XmpSidecar.Write(image, true, 5, 3, LabelNaming.BridgeSpanish, out string error);
                Check("XMP · escribe sin errores", written, error);

                XmpSidecar.TryRead(image, out int rating1, out int label1);
                Check("XMP · la calificación vuelve correcta", rating1 == 5, rating1.ToString());
                Check("XMP · la etiqueta vuelve correcta", label1 == 3, label1.ToString());

                string after = File.ReadAllText(sidecar);
                Check("XMP · conserva los ajustes de revelado",
                      after.Contains("crs:Exposure2012=\"+0.45\"") &&
                      after.Contains("crs:Temperature=\"5400\"") &&
                      after.Contains("crs:ToneCurveName2012"),
                      "se han perdido atributos crs:");
                Check("XMP · conserva los demás bloques de metadatos",
                      after.Contains("tiff:Model=\"Canon EOS 5D Mark II\"") &&
                      after.Contains("dc:creator") && after.Contains("Jaime"),
                      "se han perdido bloques ajenos");
                Check("XMP · escribe el dialecto de Bridge en español",
                      after.Contains("xmp:Label=\"Seleccionar\""), "etiqueta con nombre inesperado");

                // Quitar la etiqueta no debe dejar rastro ni tocar nada más.
                XmpSidecar.Write(image, true, 0, ColorLabels.None, LabelNaming.ColorNames, out _);
                string cleared = File.ReadAllText(sidecar);
                Check("XMP · quitar la etiqueta la borra del archivo",
                      !cleared.Contains("xmp:Label"), "ha quedado un xmp:Label");
                Check("XMP · quitar la etiqueta no toca el revelado",
                      cleared.Contains("crs:Exposure2012=\"+0.45\""), "se ha perdido el revelado");

                // Un sidecar corrupto no se toca jamás.
                string broken = Path.Combine(folder, "_MG_0002.xmp");
                File.WriteAllText(broken, "<x:xmpmeta><rdf:RDF sin cerrar");
                string brokenBefore = File.ReadAllText(broken);
                bool refused = !XmpSidecar.Write(Path.Combine(folder, "_MG_0002.CR2"), true, 4,
                                                 1, LabelNaming.ColorNames, out _);
                Check("XMP · un sidecar ilegible se rechaza", refused);
                Check("XMP · un sidecar ilegible queda intacto",
                      File.ReadAllText(broken) == brokenBefore);

                // Sin sidecar previo se crea uno mínimo.
                string fresh = Path.Combine(folder, "_MG_0003.CR2");
                XmpSidecar.Write(fresh, true, 3, 5, LabelNaming.ColorNames, out _);
                XmpSidecar.TryRead(fresh, out int rating3, out int label3);
                Check("XMP · crea el sidecar cuando no existía", rating3 == 3 && label3 == 5,
                      $"rating={rating3} label={label3}");

                // Alias: lo que ya escribió Bridge en español debe reconocerse.
                Check("XMP · reconoce «Aprobado» de Bridge como verde", ColorLabels.FromXmp("Aprobado") == 1);
                Check("XMP · reconoce «Segundo» de Bridge como amarillo", ColorLabels.FromXmp("Segundo") == 2);
                Check("XMP · reconoce «Green» de digiKam como verde", ColorLabels.FromXmp("Green") == 1);
                Check("XMP · reconoce «Magenta» de digiKam", ColorLabels.FromXmp("Magenta") == 7);
            }
            finally
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
            }
        }

        /// <summary>
        /// Prueba sobre un sidecar real del usuario. <b>Trabaja siempre sobre una
        /// copia</b>: el original no se abre para escritura en ningún momento.
        /// </summary>
        private static void TestXmpAgainstRealSidecar(string originalPath)
        {
            Console.WriteLine();
            Console.WriteLine($"=== Sidecar real: {originalPath} ===");

            if (!File.Exists(originalPath))
            {
                Check("XMP real · el archivo existe", false, originalPath);
                return;
            }

            string folder = Path.Combine(Path.GetTempPath(), "SilverSurfer-xmp-real");
            Directory.CreateDirectory(folder);

            string copy = Path.Combine(folder, Path.GetFileName(originalPath));
            string image = Path.ChangeExtension(copy, ".ARW");
            File.Copy(originalPath, copy, overwrite: true);

            try
            {
                string before = File.ReadAllText(copy);
                int attributesBefore = CountOccurrences(before, "crs:");
                Console.WriteLine($"  original: {before.Length} caracteres, {attributesBefore} propiedades crs:");

                bool written = XmpSidecar.Write(image, true, 4, 2, LabelNaming.BridgeSpanish, out string error);
                Check("XMP real · escribe sin errores", written, error);

                string after = File.ReadAllText(copy);
                int attributesAfter = CountOccurrences(after, "crs:");
                Console.WriteLine($"  resultado: {after.Length} caracteres, {attributesAfter} propiedades crs:");

                Check("XMP real · no se pierde ni una propiedad de revelado",
                      attributesAfter == attributesBefore, $"{attributesBefore} → {attributesAfter}");

                XmpSidecar.TryRead(image, out int rating, out int label);
                Check("XMP real · la calificación se relee", rating == 4, rating.ToString());
                Check("XMP real · la etiqueta se relee", label == 2, label.ToString());

                Check("XMP real · el original no se ha tocado",
                      File.ReadAllText(originalPath).Length == before.Length);
            }
            finally
            {
                try { Directory.Delete(folder, true); } catch (Exception) { }
            }
        }

        private static int CountOccurrences(string text, string needle)
        {
            int count = 0, at = 0;
            while ((at = text.IndexOf(needle, at, StringComparison.Ordinal)) >= 0) { count++; at += needle.Length; }
            return count;
        }

        /// <summary>Sidecar de muestra con la misma forma que los de Camera Raw.</summary>
        private static string SampleSidecar()
        {
            return string.Join("\n", new[]
            {
                "<?xpacket begin=\"﻿\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?>",
                "<x:xmpmeta xmlns:x=\"adobe:ns:meta/\" x:xmptk=\"Adobe XMP Core 7.0\">",
                " <rdf:RDF xmlns:rdf=\"http://www.w3.org/1999/02/22-rdf-syntax-ns#\">",
                "  <rdf:Description rdf:about=\"\"",
                "    xmlns:xmp=\"http://ns.adobe.com/xap/1.0/\"",
                "    xmlns:tiff=\"http://ns.adobe.com/tiff/1.0/\"",
                "    xmlns:dc=\"http://purl.org/dc/elements/1.1/\"",
                "    xmlns:crs=\"http://ns.adobe.com/camera-raw-settings/1.0/\"",
                "   xmp:Rating=\"2\"",
                "   xmp:Label=\"Aprobado\"",
                "   xmp:CreateDate=\"2010-11-30T02:35:11\"",
                "   tiff:Make=\"Canon\"",
                "   tiff:Model=\"Canon EOS 5D Mark II\"",
                "   crs:Version=\"16.0\"",
                "   crs:Temperature=\"5400\"",
                "   crs:Tint=\"+8\"",
                "   crs:Exposure2012=\"+0.45\"",
                "   crs:Contrast2012=\"+12\"",
                "   crs:Highlights2012=\"-40\"",
                "   crs:ToneCurveName2012=\"Contraste medio\"",
                "   crs:HasSettings=\"True\">",
                "   <dc:creator><rdf:Seq><rdf:li>Jaime</rdf:li></rdf:Seq></dc:creator>",
                "   <crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>",
                "  </rdf:Description>",
                " </rdf:RDF>",
                "</x:xmpmeta>",
                "<?xpacket end=\"w\"?>"
            });
        }

        // ============================================================== carpeta real

        /// <summary>
        /// Pasada sobre ficheros reales: mide tasa de acierto y coste por fichero.
        /// Es la prueba que de verdad importa — los contenedores sinteticos validan
        /// la logica, pero solo una camara de verdad valida las suposiciones.
        /// </summary>
        private static void ReportRealFolder(string folder, int limit)
        {
            Console.WriteLine();
            Console.WriteLine($"=== Ficheros reales: {folder} (maximo {limit}) ===");

            var stats = new Dictionary<string, Stat>(StringComparer.OrdinalIgnoreCase);
            int examined = 0, errors = 0, shown = 0;

            foreach (string path in EnumerateSafely(folder))
            {
                if (!FileTypes.IsSupported(path)) continue;
                if (examined >= limit) break;
                examined++;

                string extension = Path.GetExtension(path).ToUpperInvariant();
                if (!stats.TryGetValue(extension, out Stat stat))
                {
                    stat = new Stat();
                    stats[extension] = stat;
                }
                stat.Count++;

                try
                {
                    var clock = System.Diagnostics.Stopwatch.StartNew();

                    ExifData exif;
                    PreviewLocation preview = null;
                    using (var source = new FileDataSource(path))
                    {
                        exif = ExifParser.Read(source);
                        if (FileTypes.IsRaw(path)) preview = RawPreview.Find(source);
                    }

                    clock.Stop();
                    stat.Milliseconds += clock.Elapsed.TotalMilliseconds;
                    if (exif.HasCamera) stat.WithCamera++;
                    if (exif.HasExposure) stat.WithExposure++;
                    if (preview != null)
                    {
                        stat.WithPreview++;
                        stat.PreviewPixels += preview.Pixels;
                        stat.MinPreviewWidth = stat.MinPreviewWidth == 0
                            ? preview.Width
                            : Math.Min(stat.MinPreviewWidth, preview.Width);

                        // Comprobacion critica: si la camara ya guardase la previa
                        // girada, aplicarle ademas la etiqueta EXIF la dejaria del
                        // reves. Se cuenta cuantas previas de fotos verticales
                        // vienen en horizontal (es decir, sin girar).
                        if (Formats.ExifParser.Normalize(exif.Orientation) >= 5)
                        {
                            stat.RotatedFiles++;
                            if (preview.Width > preview.Height) stat.RotatedButPreviewLandscape++;
                        }
                    }

                    if (shown < 8)
                    {
                        shown++;
                        string previewText = preview != null ? $"previa {preview.Width}x{preview.Height}" : "";
                        Console.WriteLine($"  {Path.GetFileName(path),-26} {exif.CameraText,-24} " +
                                          $"{exif.SummaryText,-34} {previewText}");
                    }
                }
                catch (Exception ex)
                {
                    errors++;
                    Console.WriteLine($"  {Path.GetFileName(path)} -> ERROR {ex.GetType().Name}: {ex.Message}");
                }
            }

            foreach (KeyValuePair<string, Stat> entry in stats)
            {
                Stat s = entry.Value;
                Console.WriteLine($"  {entry.Key,-6} n={s.Count,-5} camara={s.WithCamera,-5} " +
                                  $"exposicion={s.WithExposure,-5} previa={s.WithPreview,-5} " +
                                  $"previa_min={s.MinPreviewWidth,-6} " +
                                  $"verticales={s.RotatedFiles}/previa_sin_girar={s.RotatedButPreviewLandscape} " +
                                  $"{s.Milliseconds / Math.Max(1, s.Count):F1} ms/fichero");
            }

            // Un RAW sin vista previa localizable seria un fallo real de diseno.
            foreach (KeyValuePair<string, Stat> entry in stats)
            {
                if (!IsRawExtension(entry.Key)) continue;
                Check($"Real · {entry.Key}: todos con vista previa",
                      entry.Value.WithPreview == entry.Value.Count,
                      $"{entry.Value.WithPreview}/{entry.Value.Count}");
                Check($"Real · {entry.Key}: todos con datos de camara",
                      entry.Value.WithCamera == entry.Value.Count,
                      $"{entry.Value.WithCamera}/{entry.Value.Count}");
                Check($"Real · {entry.Key}: previa util (>= 1024 px de ancho)",
                      entry.Value.MinPreviewWidth >= 1024,
                      entry.Value.MinPreviewWidth.ToString());
            }
            Check($"Real · sin errores en {folder}", errors == 0, $"{errors} errores");
        }

        /// <summary>
        /// Mide la generacion real de miniaturas: tiempo y, sobre todo, memoria.
        /// Un TIFF de 245 MB decodificado entero reventaria el presupuesto de RAM,
        /// asi que hay que comprobar que la decodificacion escalada de WIC funciona
        /// tambien fuera del JPEG.
        /// </summary>
        private static void BenchmarkDecoding(string folder, int limit)
        {
            Console.WriteLine();
            Console.WriteLine($"=== Decodificacion real: {folder} (maximo {limit}) ===");

            var process = System.Diagnostics.Process.GetCurrentProcess();
            long baselineWorkingSet = process.WorkingSet64;
            long peakWorkingSet = baselineWorkingSet;

            var byExtension = new Dictionary<string, Stat>(StringComparer.OrdinalIgnoreCase);
            int decoded = 0, failed = 0;
            long inputBytes = 0;

            foreach (string path in EnumerateSafely(folder))
            {
                if (!FileTypes.IsSupported(path)) continue;
                if (decoded + failed >= limit) break;

                string extension = Path.GetExtension(path).ToUpperInvariant();
                if (!byExtension.TryGetValue(extension, out Stat stat))
                {
                    stat = new Stat();
                    byExtension[extension] = stat;
                }

                var clock = System.Diagnostics.Stopwatch.StartNew();
                Imaging.DecodedImage image = Imaging.ImageLoader.Load(
                    path, FileTypes.Classify(path), 512, Imaging.LoadOptions.None);
                clock.Stop();

                stat.Count++;
                stat.Milliseconds += clock.Elapsed.TotalMilliseconds;

                if (image?.Bitmap == null)
                {
                    failed++;
                    Console.WriteLine($"  [FALLA] {Path.GetFileName(path)}");
                    continue;
                }

                decoded++;
                inputBytes += new FileInfo(path).Length;
                stat.WithPreview++;
                if (stat.MinPreviewWidth == 0 || image.Bitmap.Width < stat.MinPreviewWidth)
                    stat.MinPreviewWidth = image.Bitmap.Width;

                if (decoded <= 4)
                    Console.WriteLine($"  {Path.GetFileName(path),-42} " +
                                      $"origen {image.SourceWidth}x{image.SourceHeight} -> " +
                                      $"{image.Bitmap.Width}x{image.Bitmap.Height}  " +
                                      $"{clock.Elapsed.TotalMilliseconds:F0} ms" +
                                      (image.FromEmbeddedPreview ? "  (previa embebida)" : ""));

                image.Dispose();

                process.Refresh();
                if (process.WorkingSet64 > peakWorkingSet) peakWorkingSet = process.WorkingSet64;
            }

            foreach (KeyValuePair<string, Stat> entry in byExtension)
            {
                Stat s = entry.Value;
                Console.WriteLine($"  {entry.Key,-6} n={s.Count,-4} ok={s.WithPreview,-4} " +
                                  $"{s.Milliseconds / Math.Max(1, s.Count):F0} ms/miniatura");
            }

            Console.WriteLine($"  entrada procesada {inputBytes / (1024.0 * 1024.0):F0} MB · " +
                              $"memoria maxima del proceso {peakWorkingSet / (1024.0 * 1024.0):F0} MB");

            Check($"Decode · sin fallos en {Path.GetFileName(folder)}", failed == 0, $"{failed} fallos");
            Check("Decode · la memoria del proceso se mantiene por debajo de 400 MB",
                  peakWorkingSet < 400L * 1024 * 1024,
                  $"{peakWorkingSet / (1024.0 * 1024.0):F0} MB");
        }

        private sealed class Stat
        {
            public int Count, WithCamera, WithExposure, WithPreview, MinPreviewWidth;
            public int RotatedFiles, RotatedButPreviewLandscape;
            public long PreviewPixels;
            public double Milliseconds;
        }

        private static bool IsRawExtension(string extension)
            => FileTypes.IsRaw("x" + extension.ToLowerInvariant());

        /// <summary>Enumeracion que sobrevive a carpetas sin permisos.</summary>
        private static IEnumerable<string> EnumerateSafely(string root)
        {
            var pending = new Queue<string>();
            pending.Enqueue(root);

            while (pending.Count > 0)
            {
                string current = pending.Dequeue();

                string[] files;
                try { files = Directory.GetFiles(current); }
                catch (Exception) { continue; }
                foreach (string file in files) yield return file;

                try { foreach (string dir in Directory.GetDirectories(current)) pending.Enqueue(dir); }
                catch (Exception) { }
            }
        }

        // ============================================================== diseño

        /// <summary>
        /// Cada diseño gráfico tiene que ser legible, no sólo bonito.
        ///
        /// Un tema es un puñado de constantes de color, y ahí es facilísimo colar una
        /// pareja imposible sin notarlo: ya pasó una vez, escribiendo el nombre de la
        /// carpeta seleccionada con el color pensado para ir <i>sobre el acento</i>,
        /// que en un diseño oscuro es casi negro y caía sobre un relleno casi negro.
        /// En pantalla se veía una fila vacía.
        ///
        /// Se mide el contraste real —la razón de luminancias de la WCAG— sobre las
        /// cuatro parejas que de verdad se leen. El listón es 4,5:1 para el texto
        /// corriente y 3:1 para el secundario, que va en gris a propósito.
        /// </summary>
        private static void TestDesigns()
        {
            foreach (ThemePreset preset in ThemePreset.All())
            {
                string name = preset.Name;

                Check($"Diseño «{name}» · el nombre de la carpeta seleccionada se lee",
                      Contrast(preset.SelectedText, preset.CellSelected) >= 4.5,
                      Contrast(preset.SelectedText, preset.CellSelected).ToString("N2"));

                Check($"Diseño «{name}» · el texto corriente se lee sobre el panel",
                      Contrast(preset.Text, preset.PanelBackground) >= 4.5,
                      Contrast(preset.Text, preset.PanelBackground).ToString("N2"));

                Check($"Diseño «{name}» · los nombres de archivo se leen sobre la rejilla",
                      Contrast(preset.TextDim, preset.GridBackground) >= 3.0,
                      Contrast(preset.TextDim, preset.GridBackground).ToString("N2"));

                Check($"Diseño «{name}» · el distintivo RAW se lee sobre su chapa",
                      Contrast(preset.TextOnAccent, preset.RawBadge) >= 3.0,
                      Contrast(preset.TextOnAccent, preset.RawBadge).ToString("N2"));

                // Una celda que no se distingue del lienzo deja la rejilla sin retícula.
                Check($"Diseño «{name}» · la casilla se distingue del lienzo",
                      Distance(preset.CellBackground, preset.GridBackground) >= 8,
                      Distance(preset.CellBackground, preset.GridBackground).ToString());

                // El marco tiene que contrastar con la casilla sobre la que descansa:
                // en claro es tinta sobre papel y en oscuro al revés, y ese cambio de
                // bando es justo lo que se olvida al hacer el modo contrario.
                Check($"Diseño «{name}» · el marco del negativo se ve sobre la casilla",
                      Distance(preset.ImageBorderColor, preset.CellBackground) >= 60,
                      Distance(preset.ImageBorderColor, preset.CellBackground).ToString());
            }
        }

        /// <summary>Razón de contraste de la WCAG entre dos colores opacos.</summary>
        private static double Contrast(Color a, Color b)
        {
            double la = RelativeLuminance(a), lb = RelativeLuminance(b);
            if (la < lb) { double t = la; la = lb; lb = t; }
            return (la + 0.05) / (lb + 0.05);
        }

        private static double RelativeLuminance(Color c)
            => 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);

        private static double Linear(int channel)
        {
            double v = channel / 255.0;
            return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4);
        }

        /// <summary>Diferencia cruda entre dos colores, sumando canales.</summary>
        private static int Distance(Color a, Color b)
            => Math.Abs(a.R - b.R) + Math.Abs(a.G - b.G) + Math.Abs(a.B - b.B);

        // ============================================================== utilidades

        private static void Check(string name, bool condition, string detail = null)
        {
            if (condition)
            {
                _passed++;
                Console.WriteLine($"  [ok]    {name}");
            }
            else
            {
                _failed++;
                Console.WriteLine($"  [FALLA] {name}" + (detail != null ? $"   -> {detail}" : ""));
            }
        }

        private static string Describe(PreviewLocation preview)
            => preview == null ? "(ninguna)" : $"{preview.Width}x{preview.Height} @{preview.Offset} ({preview.Length} B)";

        private static byte[] MakeJpeg(int width, int height, Color color)
        {
            using (var bitmap = new Bitmap(width, height))
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(color);
                // Un poco de detalle: un JPEG plano se comprime a casi nada y las
                // pruebas de tamano minimo dejarian de ser significativas.
                using (var pen = new Pen(Color.White, 3))
                    for (int x = 0; x < width; x += 17)
                        graphics.DrawLine(pen, x, 0, width - x, height);

                using (var stream = new MemoryStream())
                {
                    bitmap.Save(stream, ImageFormat.Jpeg);
                    return stream.ToArray();
                }
            }
        }

        private static byte[] MakeNoise(int length)
        {
            var random = new Random(20260816);
            byte[] data = new byte[length];
            random.NextBytes(data);
            return data;
        }

        internal static void WriteUInt32BigEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)(value >> 24);
            buffer[offset + 1] = (byte)(value >> 16);
            buffer[offset + 2] = (byte)(value >> 8);
            buffer[offset + 3] = (byte)value;
        }
    }

    // ================================================================== TIFF sintetico

    /// <summary>Un IFD en construccion.</summary>
    internal sealed class Ifd
    {
        internal struct Entry
        {
            public ushort Tag;
            public ushort Type;
            public uint Count;
            public uint Inline;
            public byte[] Data;     // no nulo si el valor no cabe en cuatro bytes
        }

        internal readonly List<Entry> Entries = new List<Entry>();

        public int SizeInBytes => 2 + 12 * Entries.Count + 4;

        public void Short(ushort tag, ushort value)
            => Entries.Add(new Entry { Tag = tag, Type = 3, Count = 1, Inline = value });

        public void Long(ushort tag, uint value)
            => Entries.Add(new Entry { Tag = tag, Type = 4, Count = 1, Inline = value });

        public void Ascii(ushort tag, string text)
        {
            byte[] data = new byte[text.Length + 1];
            for (int i = 0; i < text.Length; i++) data[i] = (byte)text[i];
            Entries.Add(new Entry { Tag = tag, Type = 2, Count = (uint)data.Length, Data = data });
        }

        public void Rational(ushort tag, uint numerator, uint denominator)
        {
            byte[] data = new byte[8];
            WriteUInt32LittleEndian(data, 0, numerator);
            WriteUInt32LittleEndian(data, 4, denominator);
            Entries.Add(new Entry { Tag = tag, Type = 5, Count = 1, Data = data });
        }

        internal static void WriteUInt32LittleEndian(byte[] buffer, int offset, uint value)
        {
            buffer[offset] = (byte)value;
            buffer[offset + 1] = (byte)(value >> 8);
            buffer[offset + 2] = (byte)(value >> 16);
            buffer[offset + 3] = (byte)(value >> 24);
        }
    }

    /// <summary>
    /// Ensamblador de ficheros TIFF little-endian. Los blobs se colocan primero
    /// para que los IFD que los referencian ya conozcan su desplazamiento.
    /// </summary>
    internal sealed class TiffFile
    {
        private readonly List<byte> _bytes = new List<byte>();

        public TiffFile()
        {
            _bytes.Add((byte)'I');
            _bytes.Add((byte)'I');
            AppendUInt16(42);
            AppendUInt32(0);        // se parchea con SetFirstIfd
        }

        public int AppendBlob(byte[] data)
        {
            Align();
            int offset = _bytes.Count;
            _bytes.AddRange(data);
            return offset;
        }

        public int AppendIfd(Ifd ifd)
        {
            Align();
            int offset = _bytes.Count;
            int dataCursor = offset + ifd.SizeInBytes;

            AppendUInt16((ushort)ifd.Entries.Count);

            var deferred = new List<byte[]>();
            foreach (Ifd.Entry entry in ifd.Entries)
            {
                AppendUInt16(entry.Tag);
                AppendUInt16(entry.Type);
                AppendUInt32(entry.Count);

                if (entry.Data == null)
                {
                    AppendUInt32(entry.Inline);
                }
                else
                {
                    AppendUInt32((uint)dataCursor);
                    deferred.Add(entry.Data);
                    dataCursor += entry.Data.Length + (entry.Data.Length % 2);
                }
            }

            AppendUInt32(0);        // no hay IFD siguiente

            foreach (byte[] data in deferred)
            {
                _bytes.AddRange(data);
                if (data.Length % 2 != 0) _bytes.Add(0);
            }
            return offset;
        }

        public void SetFirstIfd(int offset)
        {
            byte[] value = new byte[4];
            Ifd.WriteUInt32LittleEndian(value, 0, (uint)offset);
            for (int i = 0; i < 4; i++) _bytes[4 + i] = value[i];
        }

        public byte[] ToArray() => _bytes.ToArray();

        private void Align() { if (_bytes.Count % 2 != 0) _bytes.Add(0); }

        private void AppendUInt16(ushort value)
        {
            _bytes.Add((byte)value);
            _bytes.Add((byte)(value >> 8));
        }

        private void AppendUInt32(uint value)
        {
            _bytes.Add((byte)value);
            _bytes.Add((byte)(value >> 8));
            _bytes.Add((byte)(value >> 16));
            _bytes.Add((byte)(value >> 24));
        }
    }

    // ================================================================== CR3 sintetico

    /// <summary>
    /// Construye un CR3 reducido pero estructuralmente fiel: <c>ftyp</c> con marca
    /// <c>crx&#32;</c>, un <c>moov</c> con la caja <c>uuid</c> de Canon que contiene
    /// CMT1/CMT2, una pista con sus tablas de muestras apuntando al <c>mdat</c>, y
    /// la caja <c>uuid</c> de nivel superior con el <c>PRVW</c>.
    /// </summary>
    internal static class Cr3Builder
    {
        private static readonly byte[] CanonMetadataUuid =
        {
            0x85, 0xC0, 0xB6, 0x87, 0x82, 0x0F, 0x11, 0xE0,
            0x81, 0x11, 0xF4, 0xCE, 0x46, 0x2B, 0x6A, 0x48
        };

        private static readonly byte[] PreviewUuid =
        {
            0xEA, 0xF4, 0x2B, 0x5E, 0x1C, 0x98, 0x4B, 0x88,
            0xB9, 0xFB, 0xB7, 0xDC, 0x40, 0x6E, 0x4D, 0x16
        };

        public static byte[] Build(byte[] previewJpeg, byte[] fullJpeg)
        {
            byte[] cmt1 = BuildCmt1();
            byte[] cmt2 = BuildCmt2();

            // El mdat se coloca al final; su posicion depende del tamano de lo
            // anterior, asi que se ensambla en dos pasadas con un marcador.
            byte[] stblPlaceholder = BuildSampleTable(0, fullJpeg.Length);

            byte[] moov = Box("moov",
                Concat(
                    Box("uuid", Concat(CanonMetadataUuid, Box("CMT1", cmt1), Box("CMT2", cmt2))),
                    Box("trak", Box("mdia", Box("minf", Box("stbl", stblPlaceholder))))));

            byte[] previewBox = Box("uuid",
                Concat(PreviewUuid, new byte[8], Box("PRVW", BuildPreviewPayload(previewJpeg))));

            byte[] ftyp = Box("ftyp", Concat(Ascii("crx "), new byte[4], Ascii("crx ")));

            int mdatHeaderStart = ftyp.Length + moov.Length + previewBox.Length;
            int fullJpegOffset = mdatHeaderStart + 8;

            // Segunda pasada: ahora se conoce el desplazamiento real.
            byte[] stbl = BuildSampleTable(fullJpegOffset, fullJpeg.Length);
            moov = Box("moov",
                Concat(
                    Box("uuid", Concat(CanonMetadataUuid, Box("CMT1", cmt1), Box("CMT2", cmt2))),
                    Box("trak", Box("mdia", Box("minf", Box("stbl", stbl))))));

            return Concat(ftyp, moov, previewBox, Box("mdat", fullJpeg));
        }

        private static byte[] BuildCmt1()
        {
            var file = new TiffFile();
            var ifd = new Ifd();
            ifd.Ascii(0x010F, "Canon");
            ifd.Ascii(0x0110, "Canon EOS R5");
            ifd.Short(0x0112, 8);           // orientacion: 90 grados a la izquierda
            file.SetFirstIfd(file.AppendIfd(ifd));
            return file.ToArray();
        }

        private static byte[] BuildCmt2()
        {
            var file = new TiffFile();
            var ifd = new Ifd();
            ifd.Rational(0x829A, 1, 500);   // ExposureTime
            ifd.Rational(0x829D, 40, 10);   // FNumber
            ifd.Short(0x8827, 800);         // ISO
            ifd.Long(0xA002, 8192);
            ifd.Long(0xA003, 5464);
            file.SetFirstIfd(file.AppendIfd(ifd));
            return file.ToArray();
        }

        /// <summary>PRVW: cabecera corta propia de Canon seguida del JPEG.</summary>
        private static byte[] BuildPreviewPayload(byte[] jpeg)
        {
            byte[] header = new byte[16];
            FormatTests.WriteUInt32BigEndian(header, 12, (uint)jpeg.Length);
            return Concat(header, jpeg);
        }

        private static byte[] BuildSampleTable(int chunkOffset, int sampleSize)
        {
            byte[] stsz = new byte[12];
            FormatTests.WriteUInt32BigEndian(stsz, 4, (uint)sampleSize);   // tamano uniforme
            FormatTests.WriteUInt32BigEndian(stsz, 8, 1);                  // una muestra

            byte[] stco = new byte[12];
            FormatTests.WriteUInt32BigEndian(stco, 4, 1);                  // un chunk
            FormatTests.WriteUInt32BigEndian(stco, 8, (uint)chunkOffset);

            return Concat(Box("stsz", stsz), Box("stco", stco));
        }

        // ------------------------------------------------------------- primitivas

        private static byte[] Box(string type, byte[] payload)
        {
            byte[] box = new byte[8 + payload.Length];
            FormatTests.WriteUInt32BigEndian(box, 0, (uint)box.Length);
            for (int i = 0; i < 4; i++) box[4 + i] = (byte)type[i];
            Buffer.BlockCopy(payload, 0, box, 8, payload.Length);
            return box;
        }

        private static byte[] Ascii(string text)
        {
            byte[] data = new byte[text.Length];
            for (int i = 0; i < text.Length; i++) data[i] = (byte)text[i];
            return data;
        }

        private static byte[] Concat(params byte[][] parts)
        {
            int total = 0;
            foreach (byte[] part in parts) total += part.Length;

            byte[] result = new byte[total];
            int cursor = 0;
            foreach (byte[] part in parts)
            {
                Buffer.BlockCopy(part, 0, result, cursor, part.Length);
                cursor += part.Length;
            }
            return result;
        }
    }
}
