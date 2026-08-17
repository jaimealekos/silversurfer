using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using SilverSurfer.Core;
using SilverSurfer.Formats;

namespace SilverSurfer.Imaging
{
    /// <summary>
    /// Cache de miniaturas en disco (segundo nivel).
    ///
    /// Guarda siempre al mismo lado mayor, <see cref="MaxEdge"/>, con independencia
    /// del tamano de celda que este usando la rejilla. Esa decision es lo que hace
    /// que mover el deslizador de zoom no invalide nada: re-generar la rejilla
    /// entera pasa a costar un par de milisegundos por celda leyendo de aqui, en vez
    /// de volver a abrir cada RAW.
    ///
    /// La clave incluye tamano y fecha del original, asi que un fichero modificado
    /// produce una clave distinta y la entrada vieja deja de usarse sola. Sin
    /// invalidacion explicita, sin base de datos, sin proceso de mantenimiento.
    /// </summary>
    internal sealed class ThumbnailStore
    {
        /// <summary>Coincide con <c>Settings.MaxThumbnailSize</c>: la celda mayor se sirve 1:1.</summary>
        public const int MaxEdge = 512;

        private const int JpegQuality = 85;

        private readonly string _root;
        private readonly Color _flattenColor;
        private readonly ImageCodecInfo _jpegCodec;
        private readonly EncoderParameters _jpegParameters;

        /// <param name="flattenColor">
        /// Color sobre el que se aplasta la transparencia al guardar en JPEG. Lo
        /// facilita la interfaz para que coincida con el fondo de celda; esta clase
        /// no conoce el tema.
        /// </param>
        public ThumbnailStore(string root, Color flattenColor)
        {
            _root = root;
            _flattenColor = flattenColor;
            _jpegCodec = FindJpegCodec();
            _jpegParameters = new EncoderParameters(1);
            _jpegParameters.Param[0] = new EncoderParameter(
                System.Drawing.Imaging.Encoder.Quality, (long)JpegQuality);
        }

        // ---------------------------------------------------------------- lectura

        /// <summary>
        /// Devuelve la imagen de la caché y, si no está, la genera y la guarda.
        ///
        /// Vive aquí —y no dentro del proveedor de miniaturas— porque tiene dos
        /// consumidores: la rejilla y el mosaico de la vista previa cuando hay varias
        /// fotos seleccionadas. Con la caché caliente, montar un mosaico de doce
        /// fotos cuesta unos milisegundos en vez de doce decodificaciones.
        /// </summary>
        public Bitmap LoadOrCreate(string path, FileKind kind, long length, DateTime modifiedUtc,
                                   bool applyDevelop)
        {
            // El estado del sidecar entra siempre en la clave, se apliquen o no sus
            // ajustes: cualquier cosa que lo cambie —girar, calificar, reeditar en
            // Camera Raw— cambia la fecha del fichero, y con ella la clave, así que
            // la miniatura se regenera sola sin vaciar nada a mano. La letra separa
            // las dos versiones, con revelado y sin él, para poder alternar al
            // instante entre ambas.
            string sidecar = XmpSidecar.GetSignature(path);
            string signature = sidecar.Length == 0
                ? string.Empty
                : (applyDevelop ? "d" : "o") + sidecar;

            DevelopSettings develop = applyDevelop ? DevelopSettings.ForImage(path) : null;
            if (develop != null && develop.IsIdentity) develop = null;

            Bitmap cached = TryLoad(path, length, modifiedUtc, signature);
            if (cached != null) return cached;

            // Las miniaturas nunca gestionan color ni revelan RAW: velocidad ante todo.
            DecodedImage decoded = ImageLoader.Load(path, kind, MaxEdge, LoadOptions.None);
            if (decoded?.Bitmap == null) return null;

            Bitmap bitmap = DevelopRenderer.Apply(decoded.Bitmap, develop);
            Save(path, length, modifiedUtc, signature, bitmap);
            return bitmap;
        }

        public Bitmap TryLoad(string path, long length, DateTime modifiedUtc, string developSignature)
        {
            try
            {
                string file = ResolvePath(path, length, modifiedUtc, developSignature);
                if (!File.Exists(file)) return null;

                byte[] data = File.ReadAllBytes(file);
                DecodedImage image = ImageLoader.DecodeBytes(data, maxEdge: 0, colorManaged: false);
                return image?.Bitmap;
            }
            catch (Exception ex)
            {
                Log.Error("ThumbnailStore.TryLoad", ex);
                return null;
            }
        }

        // ---------------------------------------------------------------- escritura

        public void Save(string path, long length, DateTime modifiedUtc, string developSignature,
                         Bitmap thumbnail)
        {
            if (thumbnail == null || _jpegCodec == null) return;

            try
            {
                string file = ResolvePath(path, length, modifiedUtc, developSignature);
                string folder = Path.GetDirectoryName(file);
                if (folder != null && !Directory.Exists(folder)) Directory.CreateDirectory(folder);

                using (Bitmap opaque = Flatten(thumbnail))
                {
                    // Escritura en dos pasos: un fallo a mitad no deja una entrada
                    // corrupta con una clave valida, que se leeria para siempre.
                    string temporary = file + ".tmp";
                    opaque.Save(temporary, _jpegCodec, _jpegParameters);

                    if (File.Exists(file)) File.Delete(file);
                    File.Move(temporary, file);
                }
            }
            catch (Exception ex)
            {
                Log.Error("ThumbnailStore.Save", ex);
            }
        }

        /// <summary>El JPEG no tiene canal alfa: se compone sobre el fondo de la rejilla.</summary>
        private Bitmap Flatten(Bitmap source)
        {
            var flattened = new Bitmap(source.Width, source.Height, PixelFormat.Format24bppRgb);
            using (Graphics graphics = Graphics.FromImage(flattened))
            {
                graphics.Clear(_flattenColor);
                graphics.CompositingQuality = CompositingQuality.HighQuality;
                graphics.PixelOffsetMode = PixelOffsetMode.Half;
                graphics.DrawImageUnscaled(source, 0, 0);
            }
            return flattened;
        }

        // ---------------------------------------------------------------- gestion

        public long ComputeSizeBytes()
        {
            try
            {
                if (!Directory.Exists(_root)) return 0;

                long total = 0;
                foreach (string file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
                {
                    try { total += new FileInfo(file).Length; }
                    catch (Exception) { }
                }
                return total;
            }
            catch (Exception ex)
            {
                Log.Error("ThumbnailStore.ComputeSizeBytes", ex);
                return 0;
            }
        }

        public void Clear()
        {
            try
            {
                if (!Directory.Exists(_root)) return;
                foreach (string folder in Directory.GetDirectories(_root))
                {
                    try { Directory.Delete(folder, recursive: true); }
                    catch (Exception) { }
                }
                foreach (string file in Directory.GetFiles(_root))
                {
                    try { File.Delete(file); }
                    catch (Exception) { }
                }
            }
            catch (Exception ex)
            {
                Log.Error("ThumbnailStore.Clear", ex);
            }
        }

        // ---------------------------------------------------------------- clave

        /// <summary>
        /// Ruta + tamano + fecha, resumidos en SHA-1. Se reparten en 256 subcarpetas
        /// por los dos primeros digitos: NTFS se atraganta con directorios de cien
        /// mil entradas, y una biblioteca fotografica los alcanza sin esfuerzo.
        /// </summary>
        private string ResolvePath(string path, long length, DateTime modifiedUtc, string developSignature)
        {
            string identity = string.Format(CultureInfo.InvariantCulture, "{0}|{1}|{2}|{3}",
                path.ToLowerInvariant(), length, modifiedUtc.Ticks, developSignature ?? string.Empty);

            string hash = Hash(identity);
            return Path.Combine(_root, hash.Substring(0, 2), hash + ".jpg");
        }

        private static string Hash(string text)
        {
            using (var sha1 = SHA1.Create())
            {
                byte[] digest = sha1.ComputeHash(Encoding.UTF8.GetBytes(text));
                var builder = new StringBuilder(digest.Length * 2);
                foreach (byte b in digest) builder.Append(b.ToString("x2", CultureInfo.InvariantCulture));
                return builder.ToString();
            }
        }

        private static ImageCodecInfo FindJpegCodec()
        {
            foreach (ImageCodecInfo codec in ImageCodecInfo.GetImageEncoders())
                if (codec.FormatID == ImageFormat.Jpeg.Guid) return codec;
            return null;
        }
    }
}
