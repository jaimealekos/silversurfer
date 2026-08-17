using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using SilverSurfer.Formats;
using SilverSurfer.Imaging;

namespace SilverSurfer.Model
{
    /// <summary>
    /// Un fichero de la carpeta actual.
    ///
    /// Se construye desde el <see cref="FileInfo"/> que ya devolvio la enumeracion
    /// del directorio: nombre, tamano y fechas vienen de la misma consulta al
    /// sistema de ficheros, sin volver a preguntar por cada elemento. En una carpeta
    /// de cinco mil fotos esa diferencia son decimas de segundo.
    ///
    /// Los metadatos EXIF se cargan de forma perezosa, solo para lo que se muestra.
    /// </summary>
    internal sealed class MediaItem : IThumbnailTarget
    {
        public MediaItem(FileInfo info)
        {
            FilePath = info.FullName;
            FileName = info.Name;
            Extension = info.Extension;
            FileLength = info.Length;
            ModifiedUtc = info.LastWriteTimeUtc;
            Kind = FileTypes.Classify(info.Name);
            State = ThumbnailState.None;
        }

        // ---------------------------------------------------------------- fichero

        public string FilePath { get; private set; }
        public string FileName { get; private set; }
        public string Extension { get; private set; }

        /// <summary>
        /// Actualiza la identidad tras renombrar. No se recrea el elemento porque la
        /// rejilla, la selección y la caché lo tienen referenciado: cambiarlo por otro
        /// obligaría a rehacer la carpeta entera y perdería la miniatura ya cargada.
        /// </summary>
        public void UpdatePath(string path)
        {
            FilePath = path;
            FileName = Path.GetFileName(path);
            Extension = Path.GetExtension(path) ?? string.Empty;
            Kind = FileTypes.Classify(FileName);
        }
        public long FileLength { get; }
        /// <summary>
        /// No es de sólo lectura porque girar reescribe el archivo, y la fecha entra
        /// en la clave de la caché de miniaturas: si no se actualizara, tras girar se
        /// volvería a servir la miniatura vieja.
        /// </summary>
        public DateTime ModifiedUtc { get; set; }
        public FileKind Kind { get; private set; }

        public DateTime ModifiedLocal => ModifiedUtc.ToLocalTime();
        public bool IsRaw => Kind == FileKind.Raw;

        /// <summary>Extension en mayusculas sin punto, para el distintivo de la celda.</summary>
        public string Badge => Extension.Length > 1
            ? Extension.Substring(1).ToUpperInvariant()
            : string.Empty;

        public string TypeText => FileTypes.Describe(FilePath);

        public string SizeText => FormatSize(FileLength);

        // ---------------------------------------------------------------- miniatura

        public Bitmap Thumbnail { get; set; }
        public ThumbnailState State { get; set; }
        public int ThumbnailSize { get; set; }

        // ---------------------------------------------------------------- calificación

        /// <summary>Estrellas, de 0 a 5. Se guarda en <c>xmp:Rating</c>.</summary>
        public int Rating { get; set; }

        /// <summary>Etiqueta de color, de 1 a 10; 0 = ninguna. Se guarda en <c>xmp:Label</c>.</summary>
        public int ColorLabel { get; set; }

        /// <summary>Ya se ha consultado el sidecar, aunque no hubiera ninguno.</summary>
        public bool XmpLoaded { get; set; }

        public bool HasRatingOrLabel => Rating > 0 || ColorLabel > 0;

        // ---------------------------------------------------------------- metadatos

        /// <summary>Metadatos EXIF; null mientras no se hayan pedido.</summary>
        public ExifData Exif { get; private set; }

        /// <summary>
        /// Carga los metadatos la primera vez que se necesitan. Se marca como
        /// cargado aunque venga vacio, para no releer un fichero sin EXIF cada vez
        /// que el usuario pasa por encima.
        /// </summary>
        public ExifData EnsureExif()
        {
            if (Exif == null) Exif = ExifParser.Read(FilePath);
            return Exif;
        }

        /// <summary>
        /// Dimensiones conocidas: primero las del EXIF, y si no las hay, las de la
        /// imagen decodificada.
        /// </summary>
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }

        public string DimensionsText
        {
            get
            {
                int width = PixelWidth, height = PixelHeight;
                if (width <= 0 || height <= 0)
                {
                    if (Exif == null) return null;
                    width = Exif.PixelWidth;
                    height = Exif.PixelHeight;
                }
                if (width <= 0 || height <= 0) return null;

                double megapixels = width * (double)height / 1_000_000.0;
                return $"{width} × {height}  ({megapixels.ToString(megapixels < 10 ? "0.0" : "0", CultureInfo.CurrentCulture)} MP)";
            }
        }

        // ---------------------------------------------------------------- formato

        public static string FormatSize(long bytes)
        {
            if (bytes < 1024) return $"{bytes} B";

            string[] units = { "KB", "MB", "GB", "TB" };
            double value = bytes / 1024.0;
            int unit = 0;

            while (value >= 1024 && unit < units.Length - 1)
            {
                value /= 1024;
                unit++;
            }
            return value.ToString(value < 10 ? "0.0" : "0", CultureInfo.CurrentCulture) + " " + units[unit];
        }

        public override string ToString() => FileName;
    }
}
