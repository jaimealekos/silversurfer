using System;
using System.Collections.Generic;
using System.Globalization;
using SilverSurfer.Core;

namespace SilverSurfer.Formats
{
    /// <summary>
    /// Extrae metadatos EXIF de JPEG, TIFF y RAW.
    ///
    /// Un unico camino sirve para casi todo porque <b>EXIF es TIFF</b>: en un JPEG
    /// vive dentro del segmento APP1, en un TIFF o en un RAW basado en TIFF es el
    /// fichero mismo. Solo el CR3 de Canon necesita desvio, y aun asi acaba en el
    /// mismo <see cref="TiffReader"/>: sus cajas <c>CMT</c> contienen TIFF completos.
    /// </summary>
    internal static class ExifParser
    {
        // -------------------------------------------------------------- IFD principal
        private const ushort TagImageWidth = 0x0100;
        private const ushort TagImageLength = 0x0101;
        private const ushort TagMake = 0x010F;
        private const ushort TagModel = 0x0110;
        private const ushort TagOrientation = 0x0112;
        private const ushort TagSoftware = 0x0131;
        private const ushort TagDateTime = 0x0132;
        private const ushort TagArtist = 0x013B;
        private const ushort TagSubIfds = 0x014A;
        private const ushort TagCopyright = 0x8298;
        private const ushort TagExifIfd = 0x8769;
        private const ushort TagGpsIfd = 0x8825;

        // -------------------------------------------------------------- IFD Exif
        private const ushort TagExposureProgram = 0x8822;
        private const ushort TagExposureTime = 0x829A;
        private const ushort TagFNumber = 0x829D;
        private const ushort TagIsoSpeed = 0x8827;
        private const ushort TagRecommendedExposureIndex = 0x8832;
        private const ushort TagDateTimeOriginal = 0x9003;
        private const ushort TagDateTimeDigitized = 0x9004;
        private const ushort TagShutterSpeedApex = 0x9201;
        private const ushort TagApertureApex = 0x9202;
        private const ushort TagExposureBias = 0x9204;
        private const ushort TagMeteringMode = 0x9207;
        private const ushort TagFlash = 0x9209;
        private const ushort TagFocalLength = 0x920A;
        private const ushort TagColorSpace = 0xA001;
        private const ushort TagPixelXDimension = 0xA002;
        private const ushort TagPixelYDimension = 0xA003;
        private const ushort TagWhiteBalance = 0xA403;
        private const ushort TagFocalLength35 = 0xA405;
        private const ushort TagBodySerial = 0xA431;
        private const ushort TagLensModel = 0xA434;

        // -------------------------------------------------------------- IFD GPS
        private const ushort TagGpsLatitudeRef = 0x0001;
        private const ushort TagGpsLatitude = 0x0002;
        private const ushort TagGpsLongitudeRef = 0x0003;
        private const ushort TagGpsLongitude = 0x0004;
        private const ushort TagGpsAltitudeRef = 0x0005;
        private const ushort TagGpsAltitude = 0x0006;

        private static readonly HashSet<string> Cr3MetadataBoxes =
            new HashSet<string>(StringComparer.Ordinal) { "CMT1", "CMT2", "CMT4" };

        // ============================================================== API

        public static ExifData Read(string path)
        {
            try
            {
                using (var source = new FileDataSource(path))
                    return Read(source);
            }
            catch (Exception ex)
            {
                Log.Error("ExifParser.Read", ex);
                return new ExifData();
            }
        }

        public static ExifData Read(DataSource source)
        {
            var data = new ExifData();
            try
            {
                if (Bmff.IsCanonCr3(source)) ReadCanonCr3(source, data);
                else ReadTiffLike(source, data);
            }
            catch (Exception ex)
            {
                Log.Error("ExifParser.Read", ex);
            }
            return data;
        }

        /// <summary>
        /// Solo la etiqueta de orientacion. La usa el cargador de imagenes, que la
        /// necesita en el camino critico de cada miniatura y no puede permitirse
        /// leer el bloque de metadatos completo.
        /// </summary>
        public static int ReadOrientation(DataSource source)
        {
            try
            {
                foreach (List<TiffEntry> entries in MainIfds(source, out TiffReader tiff))
                {
                    if (TiffReader.TryFind(entries, TagOrientation, out TiffEntry entry))
                        return Normalize((int)tiff.GetUInt(entry, 1));
                    break;      // la orientacion vive en el IFD0; no hay que seguir
                }
            }
            catch (Exception ex)
            {
                Log.Error("ExifParser.ReadOrientation", ex);
            }
            return 1;
        }

        public static int Normalize(int orientation)
            => orientation >= 1 && orientation <= 8 ? orientation : 1;

        // ============================================================== TIFF / JPEG

        private static void ReadTiffLike(DataSource source, ExifData data)
        {
            TiffReader tiff = OpenTiff(source);
            if (tiff == null) return;

            int widestWidth = 0, widestHeight = 0;
            var visited = new HashSet<long>();

            foreach (List<TiffEntry> entries in tiff.EnumerateIfds())
            {
                ApplyMainTags(tiff, entries, data);
                TrackLargest(tiff, entries, ref widestWidth, ref widestHeight);

                if (TiffReader.TryFind(entries, TagExifIfd, out TiffEntry exifIfd))
                {
                    long at = tiff.BaseOffset + tiff.GetUInt(exifIfd);
                    if (visited.Add(at)) ApplyExifTags(tiff, tiff.ReadIfd(at, out _), data);
                }

                if (TiffReader.TryFind(entries, TagGpsIfd, out TiffEntry gpsIfd))
                {
                    long at = tiff.BaseOffset + tiff.GetUInt(gpsIfd);
                    if (visited.Add(at)) ApplyGpsTags(tiff, tiff.ReadIfd(at, out _), data);
                }

                // En NEF y DNG el tamano real del sensor esta en un SubIFD.
                if (TiffReader.TryFind(entries, TagSubIfds, out TiffEntry subIfds))
                {
                    foreach (uint offset in tiff.GetUIntArray(subIfds, 8))
                    {
                        if (offset == 0) continue;
                        long at = tiff.BaseOffset + offset;
                        if (!visited.Add(at)) continue;
                        TrackLargest(tiff, tiff.ReadIfd(at, out _), ref widestWidth, ref widestHeight);
                    }
                }
            }

            // Se queda el mayor de los dos: en un JPEG el IFD1 describe la miniatura
            // de 160 px, y en un RAW el PixelXDimension puede describir la previa.
            if ((long)widestWidth * widestHeight > (long)data.PixelWidth * data.PixelHeight)
            {
                data.PixelWidth = widestWidth;
                data.PixelHeight = widestHeight;
            }
        }

        /// <summary>Abre el TIFF, saltando el envoltorio JPEG si lo hay.</summary>
        private static TiffReader OpenTiff(DataSource source)
        {
            long tiffBase = 0;
            if (Jpeg.HasSoi(source, 0))
            {
                tiffBase = Jpeg.FindExifTiffHeader(source, 0, source.Length);
                if (tiffBase < 0) return null;
            }
            return TiffReader.TryOpen(source, tiffBase);
        }

        /// <summary>IFDs principales de cualquier origen, incluido el CR3.</summary>
        private static IEnumerable<List<TiffEntry>> MainIfds(DataSource source, out TiffReader tiff)
        {
            if (Bmff.IsCanonCr3(source))
            {
                foreach (Bmff.Box box in Bmff.Collect(source, Cr3MetadataBoxes))
                {
                    if (box.Type != "CMT1") continue;
                    TiffReader reader = TiffReader.TryOpen(source, box.PayloadOffset);
                    if (reader == null) continue;
                    tiff = reader;
                    return Single(reader.ReadIfd(reader.FirstIfdOffset, out _));
                }
                tiff = null;
                return Array.Empty<List<TiffEntry>>();
            }

            tiff = OpenTiff(source);
            return tiff == null ? Array.Empty<List<TiffEntry>>() : tiff.EnumerateIfds();
        }

        private static IEnumerable<T> Single<T>(T item) { yield return item; }

        // ============================================================== CR3

        private static void ReadCanonCr3(DataSource source, ExifData data)
        {
            foreach (Bmff.Box box in Bmff.Collect(source, Cr3MetadataBoxes))
            {
                TiffReader tiff = TiffReader.TryOpen(source, box.PayloadOffset);
                if (tiff == null) continue;

                List<TiffEntry> entries = tiff.ReadIfd(tiff.FirstIfdOffset, out _);
                if (entries.Count == 0) continue;

                switch (box.Type)
                {
                    case "CMT1": ApplyMainTags(tiff, entries, data); break;
                    case "CMT2": ApplyExifTags(tiff, entries, data); break;
                    case "CMT4": ApplyGpsTags(tiff, entries, data); break;
                }
            }
        }

        // ============================================================== etiquetas

        private static void ApplyMainTags(TiffReader tiff, List<TiffEntry> entries, ExifData data)
        {
            if (entries == null || entries.Count == 0) return;

            data.Make = PreferExisting(data.Make, Ascii(tiff, entries, TagMake));
            data.Model = PreferExisting(data.Model, Ascii(tiff, entries, TagModel));
            data.Software = PreferExisting(data.Software, Ascii(tiff, entries, TagSoftware));
            data.Artist = PreferExisting(data.Artist, Ascii(tiff, entries, TagArtist));
            data.Copyright = PreferExisting(data.Copyright, Ascii(tiff, entries, TagCopyright));

            if (data.Orientation == 1 && TiffReader.TryFind(entries, TagOrientation, out TiffEntry orientation))
                data.Orientation = Normalize((int)tiff.GetUInt(orientation, 1));

            if (!data.DateTaken.HasValue)
                data.DateTaken = ParseExifDate(Ascii(tiff, entries, TagDateTime));
        }

        private static void ApplyExifTags(TiffReader tiff, List<TiffEntry> entries, ExifData data)
        {
            if (entries == null || entries.Count == 0) return;

            data.ExposureTime = PreferExisting(data.ExposureTime, Rational(tiff, entries, TagExposureTime));
            data.FNumber = PreferExisting(data.FNumber, Rational(tiff, entries, TagFNumber));
            data.FocalLength = PreferExisting(data.FocalLength, Rational(tiff, entries, TagFocalLength));
            data.ExposureBias = PreferExisting(data.ExposureBias, Rational(tiff, entries, TagExposureBias));

            // Algunas camaras dejan la etiqueta APEX cuando no escriben la directa.
            if (!data.ExposureTime.HasValue)
            {
                double? apex = Rational(tiff, entries, TagShutterSpeedApex);
                if (apex.HasValue) data.ExposureTime = Math.Pow(2.0, -apex.Value);
            }
            if (!data.FNumber.HasValue)
            {
                double? apex = Rational(tiff, entries, TagApertureApex);
                if (apex.HasValue) data.FNumber = Math.Pow(2.0, apex.Value / 2.0);
            }

            data.Iso = PreferExisting(data.Iso, ReadIso(tiff, entries));
            data.ExposureProgram = PreferExisting(data.ExposureProgram, Integer(tiff, entries, TagExposureProgram));
            data.MeteringMode = PreferExisting(data.MeteringMode, Integer(tiff, entries, TagMeteringMode));
            data.Flash = PreferExisting(data.Flash, Integer(tiff, entries, TagFlash));
            data.WhiteBalance = PreferExisting(data.WhiteBalance, Integer(tiff, entries, TagWhiteBalance));
            data.ColorSpace = PreferExisting(data.ColorSpace, Integer(tiff, entries, TagColorSpace));
            data.FocalLength35 = PreferExisting(data.FocalLength35, Integer(tiff, entries, TagFocalLength35));

            data.LensModel = PreferExisting(data.LensModel, Ascii(tiff, entries, TagLensModel));
            data.BodySerial = PreferExisting(data.BodySerial, Ascii(tiff, entries, TagBodySerial));

            DateTime? taken = ParseExifDate(Ascii(tiff, entries, TagDateTimeOriginal))
                           ?? ParseExifDate(Ascii(tiff, entries, TagDateTimeDigitized));
            if (taken.HasValue) data.DateTaken = taken;

            int width = Integer(tiff, entries, TagPixelXDimension) ?? 0;
            int height = Integer(tiff, entries, TagPixelYDimension) ?? 0;
            if ((long)width * height > (long)data.PixelWidth * data.PixelHeight)
            {
                data.PixelWidth = width;
                data.PixelHeight = height;
            }
        }

        private static void ApplyGpsTags(TiffReader tiff, List<TiffEntry> entries, ExifData data)
        {
            if (entries == null || entries.Count == 0) return;

            data.Latitude = PreferExisting(data.Latitude,
                Coordinate(tiff, entries, TagGpsLatitude, TagGpsLatitudeRef, 'S'));
            data.Longitude = PreferExisting(data.Longitude,
                Coordinate(tiff, entries, TagGpsLongitude, TagGpsLongitudeRef, 'W'));

            double? altitude = Rational(tiff, entries, TagGpsAltitude);
            if (altitude.HasValue)
            {
                int? reference = Integer(tiff, entries, TagGpsAltitudeRef);
                data.Altitude = reference == 1 ? -altitude.Value : altitude.Value;
            }
        }

        /// <summary>
        /// Sony y otras marcas escriben 65535 cuando la sensibilidad no cabe en un
        /// SHORT y ponen el valor real en <c>RecommendedExposureIndex</c>.
        /// </summary>
        private static int? ReadIso(TiffReader tiff, List<TiffEntry> entries)
        {
            int? iso = Integer(tiff, entries, TagIsoSpeed);
            if (!iso.HasValue || iso.Value == 0 || iso.Value == 65535)
            {
                int? recommended = Integer(tiff, entries, TagRecommendedExposureIndex);
                if (recommended.HasValue && recommended.Value > 0) return recommended;
            }
            return iso.HasValue && iso.Value > 0 && iso.Value != 65535 ? iso : null;
        }

        private static double? Coordinate(TiffReader tiff, List<TiffEntry> entries,
                                          ushort valueTag, ushort referenceTag, char negativeHemisphere)
        {
            if (!TiffReader.TryFind(entries, valueTag, out TiffEntry entry) || entry.Count < 3) return null;
            if (!tiff.TryGetDouble(entry, 0, out double degrees)) return null;

            tiff.TryGetDouble(entry, 1, out double minutes);
            tiff.TryGetDouble(entry, 2, out double seconds);

            double result = degrees + minutes / 60.0 + seconds / 3600.0;
            if (result < 0 || result > 180) return null;

            string reference = Ascii(tiff, entries, referenceTag);
            if (!string.IsNullOrEmpty(reference) &&
                char.ToUpperInvariant(reference[0]) == negativeHemisphere)
                result = -result;

            return result;
        }

        // ============================================================== utilidades

        private static void TrackLargest(TiffReader tiff, List<TiffEntry> entries, ref int width, ref int height)
        {
            if (!TiffReader.TryFind(entries, TagImageWidth, out TiffEntry w)) return;
            if (!TiffReader.TryFind(entries, TagImageLength, out TiffEntry h)) return;

            int candidateWidth = (int)tiff.GetUInt(w);
            int candidateHeight = (int)tiff.GetUInt(h);
            if (candidateWidth <= 0 || candidateHeight <= 0) return;

            if ((long)candidateWidth * candidateHeight > (long)width * height)
            {
                width = candidateWidth;
                height = candidateHeight;
            }
        }

        private static string Ascii(TiffReader tiff, List<TiffEntry> entries, ushort tag)
            => TiffReader.TryFind(entries, tag, out TiffEntry entry) ? tiff.GetAscii(entry) : null;

        private static double? Rational(TiffReader tiff, List<TiffEntry> entries, ushort tag)
        {
            if (!TiffReader.TryFind(entries, tag, out TiffEntry entry)) return null;
            return tiff.TryGetDouble(entry, 0, out double value) ? value : (double?)null;
        }

        private static int? Integer(TiffReader tiff, List<TiffEntry> entries, ushort tag)
        {
            if (!TiffReader.TryFind(entries, tag, out TiffEntry entry)) return null;
            return tiff.TryGetUInt(entry, 0, out uint value) ? (int)value : (int?)null;
        }

        private static string PreferExisting(string current, string candidate)
            => ExifData.IsBlank(current) && !ExifData.IsBlank(candidate) ? candidate.Trim() : current;

        private static T? PreferExisting<T>(T? current, T? candidate) where T : struct
            => current ?? candidate;

        private static DateTime? ParseExifDate(string text)
        {
            if (string.IsNullOrEmpty(text)) return null;
            text = text.Trim();

            if (DateTime.TryParseExact(text, "yyyy:MM:dd HH:mm:ss",
                    CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime exact))
                return exact;

            if (DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime loose))
                return loose;

            return null;
        }
    }
}
