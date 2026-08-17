using System;
using System.IO;
using SilverSurfer.Core;

namespace SilverSurfer.Formats
{
    /// <summary>
    /// Lee y guarda la orientación de una foto.
    ///
    /// <b>Dónde se guarda depende del formato, y no es un capricho.</b>
    ///
    /// <list type="bullet">
    /// <item><b>Negativos (RAW)</b>: en el fichero acompañante <c>.xmp</c>, como
    /// <c>tiff:Orientation</c>. Es donde lo esperan Camera Raw y Bridge, y el
    /// negativo no se toca jamás.</item>
    /// <item><b>JPEG y TIFF</b>: en la propia etiqueta EXIF del archivo. Son
    /// <b>dos bytes</b> reescritos en su sitio: ni se recodifica la imagen, ni se
    /// pierde calidad, ni cambia el tamaño del fichero. Es lo que hace cualquier
    /// gestor de fotos, y es lo único que respetan a la vez el Explorador de
    /// Windows, Photoshop y el resto del mundo.</item>
    /// <item><b>PNG, BMP y compañía</b>: no hay dónde. Se avisa y no se gira.</item>
    /// </list>
    ///
    /// Escribir dentro de un JPEG es la única vez que este programa modifica una foto
    /// del usuario. Por eso la escritura está acotada al máximo: se localiza la
    /// etiqueta validando toda la cadena —segmento APP1, cabecera TIFF, IFD0—, se
    /// escriben exactamente dos bytes en el desplazamiento encontrado, y después se
    /// vuelve a leer para confirmar. Si la etiqueta no existe, no se inventa: se
    /// avisa. Nunca se altera la longitud del fichero.
    /// </summary>
    internal static class OrientationStore
    {
        private const ushort TagOrientation = 0x0112;

        /// <summary>Dónde puede guardarse la orientación de un fichero.</summary>
        public enum Storage
        {
            /// <summary>No hay sitio: el formato no admite orientación.</summary>
            None,
            /// <summary>Etiqueta EXIF dentro del propio archivo.</summary>
            Exif,
            /// <summary>Fichero acompañante <c>.xmp</c>.</summary>
            Sidecar
        }

        public static Storage StorageFor(string path)
        {
            switch (FileTypes.Classify(path))
            {
                case FileKind.Raw:
                    return Storage.Sidecar;

                case FileKind.Bitmap:
                    return HasExifContainer(path) ? Storage.Exif : Storage.None;

                default:
                    return Storage.None;
            }
        }

        /// <summary>Sólo JPEG y TIFF llevan un bloque EXIF que se pueda reescribir.</summary>
        private static bool HasExifContainer(string path)
        {
            string extension = Path.GetExtension(path) ?? string.Empty;
            switch (extension.ToLowerInvariant())
            {
                case ".jpg": case ".jpeg": case ".jpe": case ".jfif":
                case ".tif": case ".tiff":
                    return true;
                default:
                    return false;
            }
        }

        // ================================================================ lectura

        /// <summary>
        /// Orientación vigente. En los negativos manda el sidecar si lo hay, porque
        /// es donde Camera Raw guarda los giros posteriores a la toma.
        /// </summary>
        public static int Read(string path)
        {
            try
            {
                if (FileTypes.IsRaw(path))
                {
                    int fromSidecar = XmpSidecar.ReadOrientation(path);
                    if (fromSidecar != 0) return fromSidecar;
                }

                using (var source = new FileDataSource(path))
                    return ExifParser.ReadOrientation(source);
            }
            catch (Exception)
            {
                return 1;
            }
        }

        // ================================================================ escritura

        public static bool Write(string path, int orientation, out string error)
        {
            error = null;
            orientation = ExifParser.Normalize(orientation);

            switch (StorageFor(path))
            {
                case Storage.Sidecar:
                    return XmpSidecar.WriteOrientation(path, isRaw: true, orientation, out error);

                case Storage.Exif:
                    return WriteExif(path, orientation, out error);

                default:
                    error = "Este formato no guarda la orientación.";
                    return false;
            }
        }

        /// <summary>
        /// Reescribe los dos bytes de la etiqueta de orientación en su sitio.
        /// </summary>
        private static bool WriteExif(string path, int orientation, out string error)
        {
            error = null;

            long offset;
            bool bigEndian;
            try
            {
                using (var source = new FileDataSource(path))
                {
                    if (!TryLocate(source, out offset, out bigEndian))
                    {
                        error = "El archivo no tiene etiqueta de orientación y no se puede añadir sin recomprimirlo.";
                        return false;
                    }
                }
            }
            catch (IOException ex)
            {
                error = ex.Message;
                return false;
            }

            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Write, FileShare.None))
                {
                    stream.Seek(offset, SeekOrigin.Begin);

                    var value = new byte[2];
                    if (bigEndian)
                    {
                        value[0] = (byte)(orientation >> 8);
                        value[1] = (byte)orientation;
                    }
                    else
                    {
                        value[0] = (byte)orientation;
                        value[1] = (byte)(orientation >> 8);
                    }

                    stream.Write(value, 0, value.Length);
                    stream.Flush();
                }
            }
            catch (Exception ex)
            {
                Log.Error("OrientationStore.WriteExif", ex);
                error = ex.Message;
                return false;
            }

            // Se relee para confirmar que lo escrito es lo que se quería escribir.
            int written = Read(path);
            if (written == orientation) return true;

            error = $"La comprobación posterior no cuadra (se esperaba {orientation} y hay {written}).";
            Log.Warn("OrientationStore: " + error + " en " + path);
            return false;
        }

        /// <summary>
        /// Desplazamiento absoluto del valor de la etiqueta de orientación, validando
        /// toda la cadena que lleva hasta él.
        /// </summary>
        private static bool TryLocate(DataSource source, out long offset, out bool bigEndian)
        {
            offset = 0;
            bigEndian = false;

            long tiffBase = 0;
            if (Jpeg.HasSoi(source, 0))
            {
                tiffBase = Jpeg.FindExifTiffHeader(source, 0, source.Length);
                if (tiffBase < 0) return false;
            }

            TiffReader tiff = TiffReader.TryOpen(source, tiffBase);
            if (tiff == null) return false;

            var entries = tiff.ReadIfd(tiff.FirstIfdOffset, out _);
            if (!TiffReader.TryFind(entries, TagOrientation, out TiffEntry entry)) return false;

            // Debe ser un SHORT suelto: cualquier otra cosa no es la etiqueta que
            // esperamos y no se toca.
            if (entry.Type != 3 || entry.Count != 1) return false;

            offset = tiff.ValueOffset(entry);
            bigEndian = tiff.BigEndian;
            return offset > 0 && offset + 2 <= source.Length;
        }
    }
}
