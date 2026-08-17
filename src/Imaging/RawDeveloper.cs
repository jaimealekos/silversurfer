using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using SilverSurfer.Core;
using SilverSurfer.Formats;

namespace SilverSurfer.Imaging
{
    /// <summary>
    /// Revela el negativo desde los datos del sensor con LibRaw.
    ///
    /// Sirve para dos cosas que la vista previa embebida no puede dar: la
    /// <b>exposición</b> del sidecar aplicada sobre datos lineales —que es donde
    /// significa lo que dice— y una imagen a la resolución que haga falta, sin
    /// depender de lo grande que la cámara decidiera guardar su previa.
    ///
    /// <b>Cuesta del orden de un segundo por foto</b>, así que sólo se usa en la
    /// vista grande, jamás en las miniaturas, y siempre como segundo tiempo: primero
    /// aparece la previa embebida y esto la sustituye al terminar.
    ///
    /// Sobre el balance de blancos, que era el motivo original de traer LibRaw, ver
    /// la nota al final de <see cref="Configure"/>: se investigó a fondo y no es
    /// trasladable. Se usa el de la cámara.
    /// </summary>
    internal static class RawDeveloper
    {
        /// <summary>Sin biblioteca no hay revelado; el resto del programa no se entera.</summary>
        public static bool IsAvailable => LibRawNative.IsAvailable;

        public static string LibraryVersion => LibRawNative.Version;

        // ================================================================ API

        /// <summary>
        /// Revela el fichero. Devuelve null si no se puede, en cuyo caso el que llama
        /// debe quedarse con la vista previa embebida.
        /// </summary>
        public static Bitmap Develop(string path, DevelopSettings settings, int maxEdge)
        {
            if (!LibRawNative.IsAvailable) return null;

            IntPtr handle = IntPtr.Zero;
            IntPtr image = IntPtr.Zero;

            try
            {
                handle = LibRawNative.libraw_init(0);
                if (handle == IntPtr.Zero) return Fail("no se pudo inicializar LibRaw");

                int result = LibRawNative.libraw_open_wfile(handle, path);
                if (result != 0) return Fail($"no se pudo abrir el archivo ({result})");

                result = LibRawNative.libraw_unpack(handle);
                if (result != 0) return Fail($"no se pudieron leer los datos del sensor ({result})");

                Configure(handle, settings);

                result = LibRawNative.libraw_dcraw_process(handle);
                if (result != 0) return Fail($"falló el revelado ({result})");

                image = LibRawNative.libraw_dcraw_make_mem_image(handle, out int error);
                if (image == IntPtr.Zero || error != 0) return Fail($"no se pudo obtener la imagen ({error})");

                return ToBitmap(image, maxEdge);
            }
            catch (Exception ex)
            {
                Log.Error("RawDeveloper.Develop", ex);
                return null;
            }
            finally
            {
                if (image != IntPtr.Zero) LibRawNative.libraw_dcraw_clear_mem(image);
                if (handle != IntPtr.Zero) LibRawNative.libraw_close(handle);
            }
        }

        private static Bitmap Fail(string reason)
        {
            Log.Warn("Revelado RAW: " + reason);
            return null;
        }

        // ================================================================ parámetros

        private static void Configure(IntPtr handle, DevelopSettings settings)
        {
            // Salida en sRGB de ocho bits con la curva de transferencia de sRGB, para
            // que case con lo que produce la vista previa embebida.
            LibRawNative.libraw_set_output_color(handle, LibRawNative.ColorSpaceSrgb);
            LibRawNative.libraw_set_output_bps(handle, 8);
            LibRawNative.libraw_set_gamma(handle, 0, 1.0f / 2.4f);
            LibRawNative.libraw_set_gamma(handle, 1, 12.92f);

            // Sin auto-exposición: si LibRaw ajusta el brillo por su cuenta, la
            // exposición del sidecar deja de significar lo que dice.
            LibRawNative.libraw_set_no_auto_bright(handle, 1);
            LibRawNative.libraw_set_highlight(handle, 0);

            // Interpolación lineal: sobre una previa reducida no se distingue de la
            // buena, y es varias veces más rápida en veinticuatro megapíxeles.
            LibRawNative.libraw_set_demosaic(handle, LibRawNative.DemosaicLinear);

            if (settings == null) return;

            if (Math.Abs(settings.Exposure) > 0.01)
                LibRawNative.libraw_set_bright(handle, (float)Math.Pow(2, settings.Exposure));
        }

        /*  Por qué no se aplica la temperatura de color del sidecar
         *  --------------------------------------------------------
         *  Se implementó y se midió contra un revelado real del usuario. La cadena
         *  del manual —temperatura, locus de Planck, XYZ, espacio de la cámara con la
         *  matriz que da LibRaw, recíproco— no reproduce lo que hace Camera Raw. Con
         *  un sidecar de 1862 K, sobre un negativo invertido con curva:
         *
         *      tal como se disparó   multiplicadores 1,49 / 1 / 2,85   sale cian
         *      1 / respuesta         0,33 / 1 / 4,12                   sale rojo
         *      escalado por pre_mul  0,88 / 1 / 5,54                   sale amarillo
         *
         *  El motivo es que la escala de temperatura de Adobe para un RAW no es un
         *  cuerpo negro medido con la matriz del fabricante: se define interpolando
         *  entre las dos matrices de calibración del perfil, y a 1862 K —lejísimos de
         *  los iluminantes de referencia— las dos escalas divergen mucho. Encima el
         *  revelado de Adobe incluye su perfil de cámara y su tabla de aspecto.
         *
         *  Reproducirlo exigiría implementar la cadena de color del formato DNG
         *  entera. Aplicar una conversión que se sabe equivocada es peor que no
         *  aplicar ninguna, así que se usa el balance con el que se disparó y el
         *  programa lo advierte en el rótulo de la vista previa.
         */

        // ================================================================ píxeles

        /// <summary>
        /// Pasa la imagen de LibRaw —RGB de ocho bits, contigua— a un mapa de bits de
        /// GDI+, reduciéndola de paso al tamaño pedido.
        /// </summary>
        private static Bitmap ToBitmap(IntPtr image, int maxEdge)
        {
            var header = (LibRawNative.ProcessedImage)Marshal.PtrToStructure(
                image, typeof(LibRawNative.ProcessedImage));

            if (header.Type != LibRawNative.ImageBitmap)
                return Fail("LibRaw no ha devuelto un mapa de bits");
            if (header.Bits != 8 || header.Colors != 3)
                return Fail($"formato inesperado ({header.Colors} canales de {header.Bits} bits)");
            if (header.Width == 0 || header.Height == 0)
                return Fail("imagen vacía");

            int width = header.Width, height = header.Height;
            IntPtr pixels = IntPtr.Add(image, LibRawNative.HeaderSize);

            Bitmap full = null;
            try
            {
                full = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
                BitmapData data = full.LockBits(new Rectangle(0, 0, width, height),
                                                ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var row = new byte[width * 3];
                    for (int y = 0; y < height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(pixels, y * width * 3), row, 0, row.Length);

                        unsafe
                        {
                            byte* target = (byte*)data.Scan0 + (long)y * data.Stride;
                            for (int x = 0; x < width; x++)
                            {
                                // LibRaw entrega RGB; GDI+ espera BGRA.
                                target[0] = row[x * 3 + 2];
                                target[1] = row[x * 3 + 1];
                                target[2] = row[x * 3];
                                target[3] = 255;
                                target += 4;
                            }
                        }
                    }
                }
                finally
                {
                    full.UnlockBits(data);
                }

                return Downscale(full, maxEdge);
            }
            catch (Exception)
            {
                full?.Dispose();
                throw;
            }
        }

        private static Bitmap Downscale(Bitmap source, int maxEdge)
        {
            int longest = Math.Max(source.Width, source.Height);
            if (maxEdge <= 0 || longest <= maxEdge) return source;

            double scale = (double)maxEdge / longest;
            int width = Math.Max(1, (int)Math.Round(source.Width * scale));
            int height = Math.Max(1, (int)Math.Round(source.Height * scale));

            var scaled = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            using (Graphics graphics = Graphics.FromImage(scaled))
            using (var attributes = new ImageAttributes())
            {
                graphics.CompositingMode = System.Drawing.Drawing2D.CompositingMode.SourceCopy;
                graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                attributes.SetWrapMode(System.Drawing.Drawing2D.WrapMode.TileFlipXY);

                graphics.DrawImage(source, new Rectangle(0, 0, width, height),
                                   0, 0, source.Width, source.Height, GraphicsUnit.Pixel, attributes);
            }

            source.Dispose();
            return scaled;
        }
    }
}
