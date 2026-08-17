using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using SilverSurfer.Core;
using SilverSurfer.Formats;
using SilverSurfer.Model;

namespace SilverSurfer.Ui
{
    /// <summary>Una línea del panel de metadatos: par clave/valor, o título de grupo.</summary>
    internal readonly struct MetadataRow
    {
        public readonly string Key;
        public readonly string Value;
        public readonly bool IsGroup;

        private MetadataRow(string key, string value, bool isGroup)
        {
            Key = key;
            Value = value;
            IsGroup = isGroup;
        }

        public static MetadataRow Group(string title) => new MetadataRow(title, null, true);
        public static MetadataRow Pair(string key, string value) => new MetadataRow(key, value, false);
    }

    /// <summary>
    /// Construye las filas de metadatos.
    ///
    /// Está separado de los controles porque hay dos consumidores con la misma
    /// información y distinto formato: el panel desplegable, que lo enseña todo, y
    /// el globo emergente al pasar el ratón, que sólo puede permitirse seis líneas.
    /// Tener una única fuente evita que uno diga una cosa y el otro otra.
    /// </summary>
    internal static class MetadataRows
    {
        /// <summary>Todo lo que se sabe del archivo, agrupado.</summary>
        public static List<MetadataRow> BuildFull(MediaItem item)
        {
            var rows = new List<MetadataRow>(24);
            if (item == null) return rows;

            rows.Add(MetadataRow.Group("Archivo"));
            rows.Add(MetadataRow.Pair("Nombre", item.FileName));
            rows.Add(MetadataRow.Pair("Tipo", item.TypeText));
            rows.Add(MetadataRow.Pair("Tamaño", item.SizeText));
            rows.Add(MetadataRow.Pair("Modificado", item.ModifiedLocal.ToString("g", CultureInfo.CurrentCulture)));
            AddIfPresent(rows, "Carpeta", SafeDirectoryName(item.FilePath));

            if (item.HasRatingOrLabel)
            {
                rows.Add(MetadataRow.Group("Clasificación"));
                if (item.Rating > 0)
                    rows.Add(MetadataRow.Pair("Calificación", new string('★', item.Rating) +
                                                              new string('☆', Ratings.Max - item.Rating)));
                if (ColorLabels.IsValid(item.ColorLabel))
                    rows.Add(MetadataRow.Pair("Etiqueta", ColorLabels.Describe(item.ColorLabel)));
            }

            ExifData exif = item.Exif;
            string dimensions = item.DimensionsText;

            if (!string.IsNullOrEmpty(dimensions) || exif != null)
            {
                rows.Add(MetadataRow.Group("Imagen"));
                AddIfPresent(rows, "Dimensiones", dimensions);
                if (exif != null)
                {
                    AddIfPresent(rows, "Espacio de color", exif.ColorSpaceText);
                    if (exif.Orientation != 1) AddIfPresent(rows, "Orientación", exif.OrientationText);
                }
            }

            if (exif == null) return rows;

            if (exif.HasCamera || !ExifData.IsBlank(exif.LensModel))
            {
                rows.Add(MetadataRow.Group("Cámara"));
                AddIfPresent(rows, "Modelo", exif.CameraText);
                AddIfPresent(rows, "Objetivo", exif.LensModel);
                AddIfPresent(rows, "Nº de serie", exif.BodySerial);
            }

            if (exif.HasExposure)
            {
                rows.Add(MetadataRow.Group("Exposición"));
                AddIfPresent(rows, "Velocidad", exif.ShutterText);
                AddIfPresent(rows, "Abertura", exif.ApertureText);
                AddIfPresent(rows, "Sensibilidad", exif.IsoText);
                AddIfPresent(rows, "Focal", exif.FocalText);
                AddIfPresent(rows, "Compensación", exif.ExposureBiasText);
                AddIfPresent(rows, "Programa", exif.ExposureProgramText);
                AddIfPresent(rows, "Medición", exif.MeteringText);
                AddIfPresent(rows, "Flash", exif.FlashText);
                AddIfPresent(rows, "Balance de blancos", exif.WhiteBalanceText);
            }

            if (exif.DateTaken.HasValue)
            {
                rows.Add(MetadataRow.Group("Fecha"));
                rows.Add(MetadataRow.Pair("Captura",
                    exif.DateTaken.Value.ToString("F", CultureInfo.CurrentCulture)));
            }

            if (exif.HasLocation)
            {
                rows.Add(MetadataRow.Group("Ubicación"));
                AddIfPresent(rows, "Coordenadas", exif.LocationText);
            }

            if (!ExifData.IsBlank(exif.Artist) || !ExifData.IsBlank(exif.Copyright) ||
                !ExifData.IsBlank(exif.Software))
            {
                rows.Add(MetadataRow.Group("Autoría"));
                AddIfPresent(rows, "Autor", exif.Artist);
                AddIfPresent(rows, "Copyright", exif.Copyright);
                AddIfPresent(rows, "Software", exif.Software);
            }

            return rows;
        }

        /// <summary>
        /// Lo imprescindible para el globo emergente: seis líneas como mucho, sin
        /// títulos de grupo. Si no cabe de un vistazo, no sirve.
        /// </summary>
        public static List<MetadataRow> BuildCompact(MediaItem item)
        {
            var rows = new List<MetadataRow>(6);
            if (item == null) return rows;

            ExifData exif = item.Exif;

            AddIfPresent(rows, "Dimensiones", item.DimensionsText);
            if (exif != null)
            {
                AddIfPresent(rows, "Cámara", exif.CameraText);
                AddIfPresent(rows, "Objetivo", exif.LensModel);

                string exposure = exif.SummaryText;
                if (!string.IsNullOrEmpty(exposure)) rows.Add(MetadataRow.Pair("Exposición", exposure));

                if (exif.DateTaken.HasValue)
                    rows.Add(MetadataRow.Pair("Captura",
                        exif.DateTaken.Value.ToString("g", CultureInfo.CurrentCulture)));
            }

            // La etiqueta no se repite aquí: el globo ya la muestra arriba, con su
            // color, junto a las estrellas.
            rows.Add(MetadataRow.Pair("Tamaño", $"{item.SizeText}   ·   {item.TypeText}"));
            return rows;
        }

        /// <summary>Resumen de una selección múltiple.</summary>
        public static List<MetadataRow> BuildMultiple(IList<MediaItem> items)
        {
            var rows = new List<MetadataRow>(6);
            if (items == null || items.Count == 0) return rows;

            long bytes = 0;
            int raw = 0, rated = 0, labelled = 0;
            foreach (MediaItem item in items)
            {
                bytes += item.FileLength;
                if (item.IsRaw) raw++;
                if (item.Rating > 0) rated++;
                if (item.ColorLabel > 0) labelled++;
            }

            rows.Add(MetadataRow.Group("Selección"));
            rows.Add(MetadataRow.Pair("Elementos", items.Count.ToString(CultureInfo.CurrentCulture)));
            if (raw > 0) rows.Add(MetadataRow.Pair("Negativos", raw.ToString(CultureInfo.CurrentCulture)));
            rows.Add(MetadataRow.Pair("Tamaño total", MediaItem.FormatSize(bytes)));
            if (rated > 0) rows.Add(MetadataRow.Pair("Con estrellas", rated.ToString(CultureInfo.CurrentCulture)));
            if (labelled > 0) rows.Add(MetadataRow.Pair("Etiquetadas", labelled.ToString(CultureInfo.CurrentCulture)));

            return rows;
        }

        private static void AddIfPresent(List<MetadataRow> rows, string key, string value)
        {
            if (!ExifData.IsBlank(value)) rows.Add(MetadataRow.Pair(key, value));
        }

        private static string SafeDirectoryName(string path)
        {
            try { return Path.GetDirectoryName(path); }
            catch (Exception) { return null; }
        }
    }
}
