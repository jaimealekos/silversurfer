using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using SilverSurfer.Core;

namespace SilverSurfer.Formats
{
    /// <summary>
    /// Los ajustes de revelado de Camera Raw guardados en el sidecar <c>.xmp</c>.
    ///
    /// <b>Qué se lee y qué no, y por qué.</b> Camera Raw revela a partir de los datos
    /// crudos del sensor; aquí sólo tenemos la vista previa JPEG que la cámara metió
    /// dentro del RAW, ya revelada por ella. Sobre esa imagen hay ajustes que se
    /// reproducen tal cual y otros que no se pueden reproducir en absoluto:
    ///
    /// <list type="bullet">
    /// <item><b>Exactos</b>: las curvas de tono —la maestra y las de cada canal— y el
    /// recorte, el ángulo y el paso a blanco y negro. La curva se define en el mismo
    /// espacio de 0 a 255 en el que la aplica Camera Raw.</item>
    /// <item><b>Aproximados</b>: exposición, contraste, altas luces, sombras, blancos,
    /// negros, intensidad y saturación. Actúan sobre una imagen ya revelada, no sobre
    /// los datos lineales del sensor, así que el resultado se parece pero no es
    /// idéntico.</item>
    /// <item><b>No reproducible</b>: el <b>balance de blancos</b>. La temperatura de
    /// Camera Raw se define contra los multiplicadores del sensor y el perfil de la
    /// cámara, no contra una imagen en sRGB; aplicarla como razón de iluminantes da un
    /// resultado peor que no aplicarla. Se lee sólo para poder avisar de que la foto
    /// lleva un balance personalizado que no se está viendo.</item>
    /// </list>
    /// </summary>
    internal sealed class DevelopSettings
    {
        private const string CrsNamespace = "crs:";

        public double Exposure { get; private set; }
        public double Contrast { get; private set; }
        public double Highlights { get; private set; }
        public double Shadows { get; private set; }
        public double Whites { get; private set; }
        public double Blacks { get; private set; }
        public double Vibrance { get; private set; }
        public double Saturation { get; private set; }
        public bool Grayscale { get; private set; }

        public ToneCurve Curve { get; private set; }
        public ToneCurve RedCurve { get; private set; }
        public ToneCurve GreenCurve { get; private set; }
        public ToneCurve BlueCurve { get; private set; }

        public bool HasCrop { get; private set; }
        public double CropLeft { get; private set; }
        public double CropTop { get; private set; }
        public double CropRight { get; private set; } = 1;
        public double CropBottom { get; private set; } = 1;
        public double CropAngle { get; private set; }

        /// <summary>Hay un balance de blancos personalizado que no se puede aplicar.</summary>
        public bool HasCustomWhiteBalance { get; private set; }
        public double Temperature { get; private set; }
        public double Tint { get; private set; }

        /// <summary>Identifica esta versión del sidecar, para la clave de caché.</summary>
        public string Signature { get; private set; } = string.Empty;

        /// <summary>No hay nada que aplicar: se puede saltar todo el revelado.</summary>
        public bool IsIdentity =>
            Math.Abs(Exposure) < 0.005 && Math.Abs(Contrast) < 0.5 &&
            Math.Abs(Highlights) < 0.5 && Math.Abs(Shadows) < 0.5 &&
            Math.Abs(Whites) < 0.5 && Math.Abs(Blacks) < 0.5 &&
            Math.Abs(Vibrance) < 0.5 && Math.Abs(Saturation) < 0.5 &&
            !Grayscale && !HasCrop && Math.Abs(CropAngle) < 0.01 &&
            Curve == null && RedCurve == null && GreenCurve == null && BlueCurve == null;

        // ================================================================ lectura

        /// <summary>Ajustes del sidecar de una imagen, o null si no hay o no aportan nada.</summary>
        public static DevelopSettings ForImage(string imagePath)
        {
            try
            {
                string sidecar = XmpSidecar.FindExisting(imagePath);
                if (sidecar == null) return null;

                var info = new FileInfo(sidecar);
                string text = File.ReadAllText(sidecar, Encoding.UTF8);

                DevelopSettings settings = Parse(text);
                if (settings == null) return null;

                // La firma entra en la clave de caché: si se reedita en Camera Raw,
                // el sidecar cambia de fecha y la miniatura se regenera sola.
                settings.Signature = string.Format(CultureInfo.InvariantCulture,
                    "{0}:{1}", info.Length, info.LastWriteTimeUtc.Ticks);

                return settings;
            }
            catch (IOException)
            {
                return null;
            }
            catch (Exception ex)
            {
                Log.Error("DevelopSettings.ForImage", ex);
                return null;
            }
        }

        public static DevelopSettings Parse(string xmp)
        {
            if (string.IsNullOrEmpty(xmp)) return null;
            if (xmp.IndexOf(CrsNamespace, StringComparison.Ordinal) < 0) return null;

            var settings = new DevelopSettings
            {
                Exposure = Number(xmp, "Exposure2012"),
                Contrast = Number(xmp, "Contrast2012"),
                Highlights = Number(xmp, "Highlights2012"),
                Shadows = Number(xmp, "Shadows2012"),
                Whites = Number(xmp, "Whites2012"),
                Blacks = Number(xmp, "Blacks2012"),
                Vibrance = Number(xmp, "Vibrance"),
                Saturation = Number(xmp, "Saturation"),
                Grayscale = Flag(xmp, "ConvertToGrayscale"),
                Temperature = Number(xmp, "Temperature"),
                Tint = Number(xmp, "Tint")
            };

            settings.HasCustomWhiteBalance =
                string.Equals(Attribute(xmp, "WhiteBalance"), "Custom", StringComparison.OrdinalIgnoreCase);

            settings.Curve = ToneCurve.Parse(Sequence(xmp, "ToneCurvePV2012"));
            settings.RedCurve = ToneCurve.Parse(Sequence(xmp, "ToneCurvePV2012Red"));
            settings.GreenCurve = ToneCurve.Parse(Sequence(xmp, "ToneCurvePV2012Green"));
            settings.BlueCurve = ToneCurve.Parse(Sequence(xmp, "ToneCurvePV2012Blue"));

            settings.CropAngle = Number(xmp, "CropAngle");
            if (Flag(xmp, "HasCrop"))
            {
                settings.HasCrop = true;
                settings.CropLeft = Number(xmp, "CropLeft");
                settings.CropTop = Number(xmp, "CropTop");
                settings.CropRight = Has(xmp, "CropRight") ? Number(xmp, "CropRight") : 1;
                settings.CropBottom = Has(xmp, "CropBottom") ? Number(xmp, "CropBottom") : 1;

                if (settings.CropRight <= settings.CropLeft || settings.CropBottom <= settings.CropTop)
                    settings.HasCrop = false;
            }

            return settings;
        }

        // ---------------------------------------------------------------- extracción

        /// <summary>
        /// Busca <c>crs:Nombre="valor"</c>. Se hace por texto y no con un analizador
        /// XML porque esto se llama para cada miniatura de la carpeta: analizar ocho
        /// kilobytes de XML por foto se nota, y buscar dos docenas de atributos no.
        /// </summary>
        private static string Attribute(string xmp, string name)
        {
            string needle = CrsNamespace + name + "=\"";
            int at = xmp.IndexOf(needle, StringComparison.Ordinal);
            if (at < 0) return null;

            int start = at + needle.Length;
            int end = xmp.IndexOf('"', start);
            return end > start ? xmp.Substring(start, end - start) : string.Empty;
        }

        private static bool Has(string xmp, string name) => Attribute(xmp, name) != null;

        private static double Number(string xmp, string name)
        {
            string text = Attribute(xmp, name);
            if (string.IsNullOrEmpty(text)) return 0;

            // Camera Raw escribe los positivos con signo: "+0.45".
            text = text.TrimStart('+');
            return double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                ? value : 0;
        }

        private static bool Flag(string xmp, string name)
            => string.Equals(Attribute(xmp, name), "True", StringComparison.OrdinalIgnoreCase);

        /// <summary>Contenido de una secuencia <c>&lt;crs:X&gt;&lt;rdf:Seq&gt;…</c>.</summary>
        private static List<string> Sequence(string xmp, string name)
        {
            string open = "<" + CrsNamespace + name + ">";
            int at = xmp.IndexOf(open, StringComparison.Ordinal);
            if (at < 0) return null;

            int end = xmp.IndexOf("</" + CrsNamespace + name + ">", at, StringComparison.Ordinal);
            if (end < 0) return null;

            var items = new List<string>(8);
            int cursor = at;
            while (true)
            {
                int itemStart = xmp.IndexOf("<rdf:li>", cursor, StringComparison.Ordinal);
                if (itemStart < 0 || itemStart > end) break;

                itemStart += "<rdf:li>".Length;
                int itemEnd = xmp.IndexOf("</rdf:li>", itemStart, StringComparison.Ordinal);
                if (itemEnd < 0 || itemEnd > end) break;

                items.Add(xmp.Substring(itemStart, itemEnd - itemStart));
                cursor = itemEnd;
            }
            return items;
        }
    }

    /// <summary>
    /// Una curva de tono de Camera Raw: puntos "entrada, salida" de 0 a 255,
    /// resueltos a una tabla de 256 entradas.
    /// </summary>
    internal sealed class ToneCurve
    {
        private ToneCurve(byte[] table) { Table = table; }

        /// <summary>Tabla de consulta lista para aplicar.</summary>
        public byte[] Table { get; }

        /// <summary>Devuelve null si la curva es la identidad o no es válida.</summary>
        public static ToneCurve Parse(List<string> points)
        {
            if (points == null || points.Count < 2) return null;

            var xs = new List<int>(points.Count);
            var ys = new List<int>(points.Count);

            foreach (string point in points)
            {
                int comma = point.IndexOf(',');
                if (comma <= 0) continue;

                if (!int.TryParse(point.Substring(0, comma).Trim(), NumberStyles.Integer,
                                  CultureInfo.InvariantCulture, out int x)) continue;
                if (!int.TryParse(point.Substring(comma + 1).Trim(), NumberStyles.Integer,
                                  CultureInfo.InvariantCulture, out int y)) continue;

                xs.Add(Math.Max(0, Math.Min(255, x)));
                ys.Add(Math.Max(0, Math.Min(255, y)));
            }

            if (xs.Count < 2) return null;

            // Dos puntos en las esquinas es la curva lineal: no hay nada que hacer.
            if (xs.Count == 2 && xs[0] == 0 && ys[0] == 0 && xs[1] == 255 && ys[1] == 255) return null;

            return new ToneCurve(BuildTable(xs, ys));
        }

        /// <summary>
        /// Interpolación suave entre puntos con la función de Hermite.
        ///
        /// Camera Raw usa una spline propia; ésta pasa exactamente por los mismos
        /// puntos y tiene derivada nula en ellos, que es lo que evita los escalones
        /// visibles en un degradado. Para mirar fotos, la diferencia no se aprecia.
        /// </summary>
        private static byte[] BuildTable(List<int> xs, List<int> ys)
        {
            var table = new byte[256];
            for (int v = 0; v < 256; v++)
            {
                int i = 0;
                while (i < xs.Count - 2 && v > xs[i + 1]) i++;

                double x0 = xs[i], x1 = xs[i + 1];
                double y0 = ys[i], y1 = ys[i + 1];

                double t = x1 > x0 ? (v - x0) / (x1 - x0) : 0;
                t = Math.Max(0, Math.Min(1, t));

                double smooth = t * t * (3 - 2 * t);
                double y = y0 + (y1 - y0) * smooth;

                table[v] = (byte)Math.Max(0, Math.Min(255, Math.Round(y)));
            }
            return table;
        }
    }
}
