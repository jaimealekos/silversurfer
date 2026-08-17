using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Media.Imaging;
using SilverSurfer.Core;
using SilverSurfer.Formats;
using MediaFormats = System.Windows.Media.PixelFormats;

namespace SilverSurfer.Imaging
{
    /// <summary>Que quiere quien pide una imagen.</summary>
    [Flags]
    internal enum LoadOptions
    {
        None = 0,
        /// <summary>Convertir del perfil ICC incrustado a sRGB. Cuesta unos ms; solo para la previa grande.</summary>
        ColorManaged = 1,
        /// <summary>Permitir revelar el RAW con el codec del sistema si la previa embebida se queda corta.</summary>
        AllowRawCodec = 2
    }

    /// <summary>Resultado de una decodificacion.</summary>
    internal sealed class DecodedImage : IDisposable
    {
        public Bitmap Bitmap { get; set; }
        /// <summary>Tamano de la fuente decodificada, antes de reducir.</summary>
        public int SourceWidth { get; set; }
        public int SourceHeight { get; set; }
        /// <summary>Procede de la vista previa que la camara escribio dentro del RAW.</summary>
        public bool FromEmbeddedPreview { get; set; }
        /// <summary>Hay una version de mas resolucion disponible si se revela el RAW.</summary>
        public bool CanUpgrade { get; set; }

        public void Dispose()
        {
            Bitmap?.Dispose();
            Bitmap = null;
        }
    }

    /// <summary>
    /// Decodifica a <see cref="Bitmap"/> de GDI+ usando WIC, el motor de imagen del
    /// propio Windows.
    ///
    /// La clave de rendimiento esta en <c>DecodePixelWidth</c>: para un JPEG, WIC
    /// aprovecha la estructura de la DCT para decodificar directamente a 1/2, 1/4 u
    /// 1/8 de tamano y rematar con un remuestreo. Pedir 400 px de una foto de 6000
    /// cuesta una fraccion de decodificarla entera, y evita reservar los 96 MB del
    /// mapa de bits completo. Es la diferencia entre una rejilla fluida y un visor
    /// que traga un gigabyte por carpeta.
    ///
    /// Toda la dependencia de WIC esta encerrada en este fichero. Cambiarla por
    /// interoperabilidad COM directa —y quitar asi <c>PresentationCore</c>— seria
    /// una sustitucion local.
    /// </summary>
    internal static class ImageLoader
    {
        /// <summary>Estado del codec RAW del sistema; se descubre al primer intento.</summary>
        private enum CodecState { Unknown, Available, Missing }

        private static CodecState _rawCodec = CodecState.Unknown;
        private static readonly object CodecSync = new object();

        // ============================================================== API

        public static DecodedImage Load(string path, FileKind kind, int maxEdge, LoadOptions options)
        {
            if (string.IsNullOrEmpty(path)) return null;

            try
            {
                return kind == FileKind.Raw
                    ? LoadRaw(path, maxEdge, options)
                    : LoadBitmap(path, maxEdge, options);
            }
            catch (Exception ex)
            {
                Log.Error("ImageLoader.Load " + Path.GetFileName(path), ex);
                return null;
            }
        }

        /// <summary>Decodifica un bloque de bytes ya en memoria (previa embebida, cache).</summary>
        public static DecodedImage DecodeBytes(byte[] data, int maxEdge, bool colorManaged)
        {
            if (data == null || data.Length < 16) return null;

            try
            {
                using (var stream = new MemoryStream(data, writable: false))
                    return DecodeStream(stream, maxEdge, colorManaged);
            }
            catch (Exception ex)
            {
                Log.Error("ImageLoader.DecodeBytes", ex);
                return null;
            }
        }

        /// <summary>
        /// Si el sistema puede revelar RAW. En Windows 11 lo aporta la extension
        /// gratuita <i>Raw Image Extension</i>; si no esta, se trabaja igual con las
        /// vistas previas embebidas.
        /// </summary>
        public static bool RawCodecAvailable
        {
            get { lock (CodecSync) return _rawCodec != CodecState.Missing; }
        }

        // ============================================================== RAW

        private static DecodedImage LoadRaw(string path, int maxEdge, LoadOptions options)
        {
            bool colorManaged = (options & LoadOptions.ColorManaged) != 0;
            RawPreviewResult preview = RawPreview.Extract(path);

            if (preview?.Data != null)
            {
                // Si la previa embebida se queda corta para lo que se ha pedido y el
                // sistema sabe revelar RAW, merece la pena el camino lento.
                bool wantsMore = maxEdge > 0 && Math.Max(preview.Width, preview.Height) < maxEdge * 0.9;
                bool mayUpgrade = (options & LoadOptions.AllowRawCodec) != 0 && wantsMore;

                if (mayUpgrade)
                {
                    DecodedImage upgraded = DecodeWithSystemCodec(path, maxEdge, colorManaged,
                                                                  ReadOrientation(path));
                    if (upgraded != null) return upgraded;
                }

                DecodedImage image = DecodeBytes(preview.Data, maxEdge, colorManaged);
                if (image != null)
                {
                    // La del sidecar manda sobre la que traía el negativo: es donde
                    // quedan los giros posteriores a la toma.
                    Orientation.Apply(image.Bitmap, ReadOrientation(path));
                    image.SourceWidth = preview.Width;
                    image.SourceHeight = preview.Height;
                    image.FromEmbeddedPreview = true;
                    image.CanUpgrade = wantsMore && RawCodecAvailable;
                    return image;
                }
            }

            // Sin previa localizable: unica salida es el codec del sistema.
            return DecodeWithSystemCodec(path, maxEdge, colorManaged, orientation: 0);
        }

        /// <summary>
        /// Revela el RAW con el codec instalado en Windows. Cuesta del orden de un
        /// segundo, asi que jamas se llama para miniaturas: solo para mejorar la
        /// previa grande cuando la embebida no da la resolucion necesaria.
        /// </summary>
        private static DecodedImage DecodeWithSystemCodec(string path, int maxEdge, bool colorManaged, int orientation)
        {
            lock (CodecSync) { if (_rawCodec == CodecState.Missing) return null; }

            try
            {
                DecodedImage image;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                    image = DecodeStream(stream, maxEdge, colorManaged);

                if (image?.Bitmap == null) return null;

                lock (CodecSync) { _rawCodec = CodecState.Available; }

                if (orientation == 0) orientation = ReadOrientation(path);
                Orientation.ApplyUnlessAlreadyUpright(image.Bitmap, orientation,
                                                      image.SourceWidth, image.SourceHeight);
                return image;
            }
            catch (NotSupportedException)
            {
                // No hay codec para este formato: se anota y no se vuelve a intentar.
                lock (CodecSync) { _rawCodec = CodecState.Missing; }
                return null;
            }
            catch (FileFormatException)
            {
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("ImageLoader.DecodeWithSystemCodec", ex);
                return null;
            }
        }

        /// <summary>
        /// Orientación vigente, con el sidecar por delante del EXIF del archivo.
        ///
        /// Es importante que pase por aquí y no por <c>ExifParser</c> a secas: al
        /// girar un negativo, el giro se guarda en el sidecar y el RAW no se toca. Si
        /// la decodificación leyera sólo el EXIF del RAW, la foto volvería a su
        /// posición original en cuanto se regenerase la miniatura.
        /// </summary>
        private static int ReadOrientation(string path) => OrientationStore.Read(path);

        // ============================================================== mapas de bits

        private static DecodedImage LoadBitmap(string path, int maxEdge, LoadOptions options)
        {
            bool colorManaged = (options & LoadOptions.ColorManaged) != 0;

            DecodedImage image;
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                                               bufferSize: 64 * 1024))
                image = DecodeStream(stream, maxEdge, colorManaged);

            if (image?.Bitmap == null) return null;

            Orientation.Apply(image.Bitmap, ReadOrientation(path));
            return image;
        }

        // ============================================================== nucleo WIC

        /// <summary>
        /// Dos pasadas sobre el mismo flujo: la primera solo lee la cabecera para
        /// conocer el tamano —WIC no decodifica pixeles para eso—, y la segunda pide
        /// ya la decodificacion al tamano exacto que hace falta.
        /// </summary>
        private static DecodedImage DecodeStream(Stream stream, int maxEdge, bool colorManaged)
        {
            if (!TryReadDimensions(stream, out int sourceWidth, out int sourceHeight)) return null;

            var image = new BitmapImage();
            stream.Position = 0;

            image.BeginInit();
            image.StreamSource = stream;
            image.CacheOption = BitmapCacheOption.OnLoad;      // decodifica ya y suelta el flujo
            image.CreateOptions = colorManaged
                ? BitmapCreateOptions.None                     // convierte del perfil ICC a sRGB
                : BitmapCreateOptions.IgnoreColorProfile;      // mas rapido: para miniaturas

            // Solo se reduce, nunca se amplia: fijar el lado mayor conserva la proporcion.
            if (maxEdge > 0 && (sourceWidth > maxEdge || sourceHeight > maxEdge))
            {
                if (sourceWidth >= sourceHeight) image.DecodePixelWidth = maxEdge;
                else image.DecodePixelHeight = maxEdge;
            }

            image.EndInit();
            image.Freeze();

            Bitmap bitmap = ToGdiBitmap(image);
            if (bitmap == null) return null;

            return new DecodedImage
            {
                Bitmap = bitmap,
                SourceWidth = sourceWidth,
                SourceHeight = sourceHeight
            };
        }

        private static bool TryReadDimensions(Stream stream, out int width, out int height)
        {
            width = 0;
            height = 0;
            stream.Position = 0;

            BitmapDecoder decoder = BitmapDecoder.Create(
                stream,
                BitmapCreateOptions.IgnoreColorProfile | BitmapCreateOptions.PreservePixelFormat,
                BitmapCacheOption.None);

            if (decoder.Frames.Count == 0) return false;

            BitmapFrame frame = decoder.Frames[0];
            width = frame.PixelWidth;
            height = frame.PixelHeight;
            return width > 0 && height > 0;
        }

        /// <summary>
        /// Copia los pixeles al mapa de bits de GDI+ <b>directamente sobre su memoria</b>.
        /// Sin buffer intermedio: para una imagen de 4000x3000 eso ahorra 48 MB de
        /// reserva y una copia completa.
        /// </summary>
        private static Bitmap ToGdiBitmap(BitmapSource source)
        {
            BitmapSource premultiplied = source;
            if (source.Format != MediaFormats.Pbgra32)
            {
                var converted = new FormatConvertedBitmap(source, MediaFormats.Pbgra32, null, 0);
                converted.Freeze();
                premultiplied = converted;
            }

            int width = premultiplied.PixelWidth;
            int height = premultiplied.PixelHeight;
            if (width <= 0 || height <= 0) return null;

            var bitmap = new Bitmap(width, height, PixelFormat.Format32bppPArgb);
            BitmapData locked = bitmap.LockBits(new Rectangle(0, 0, width, height),
                                                ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                premultiplied.CopyPixels(System.Windows.Int32Rect.Empty,
                                         locked.Scan0, locked.Stride * height, locked.Stride);
            }
            finally
            {
                bitmap.UnlockBits(locked);
            }
            return bitmap;
        }
    }
}
