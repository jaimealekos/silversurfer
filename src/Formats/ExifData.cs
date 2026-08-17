using System;
using System.Globalization;

namespace SilverSurfer.Formats
{
    /// <summary>
    /// Metadatos ya normalizados: valores en unidades fisicas (segundos, milimetros,
    /// grados), no los enteros crudos del TIFF.
    ///
    /// El formateo vive aqui y no en la interfaz por una razon concreta: convertir
    /// 0,004 s en "1/250 s" es conocimiento del dominio fotografico, no de pintado.
    /// La cultura del usuario decide el separador decimal — en Espana, coma.
    /// </summary>
    internal sealed class ExifData
    {
        public static readonly ExifData Empty = new ExifData();

        // ---------------------------------------------------------------- camara
        public string Make { get; set; }
        public string Model { get; set; }
        public string LensModel { get; set; }
        public string BodySerial { get; set; }
        public string Software { get; set; }
        public string Artist { get; set; }
        public string Copyright { get; set; }

        // ---------------------------------------------------------------- toma
        public DateTime? DateTaken { get; set; }
        public double? ExposureTime { get; set; }
        public double? FNumber { get; set; }
        public int? Iso { get; set; }
        public double? FocalLength { get; set; }
        public int? FocalLength35 { get; set; }
        public double? ExposureBias { get; set; }
        public int? MeteringMode { get; set; }
        public int? ExposureProgram { get; set; }
        public int? Flash { get; set; }
        public int? WhiteBalance { get; set; }
        public int? ColorSpace { get; set; }

        // ---------------------------------------------------------------- imagen
        public int Orientation { get; set; } = 1;
        public int PixelWidth { get; set; }
        public int PixelHeight { get; set; }

        // ---------------------------------------------------------------- gps
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public double? Altitude { get; set; }

        public bool HasCamera => !IsBlank(Make) || !IsBlank(Model);

        public bool HasExposure => ExposureTime.HasValue || FNumber.HasValue
                                || Iso.HasValue || FocalLength.HasValue;

        public bool HasLocation => Latitude.HasValue && Longitude.HasValue;

        // ---------------------------------------------------------------- textos

        /// <summary>"SONY ILCE-7RM5" evitando repetir la marca si el modelo ya la lleva.</summary>
        public string CameraText
        {
            get
            {
                if (IsBlank(Model)) return Clean(Make);
                if (IsBlank(Make)) return Clean(Model);

                string make = Clean(Make);
                string model = Clean(Model);
                return model.StartsWith(make, StringComparison.OrdinalIgnoreCase)
                    ? model
                    : make + " " + model;
            }
        }

        /// <summary>Velocidad de obturacion en notacion fotografica.</summary>
        public string ShutterText
        {
            get
            {
                if (!ExposureTime.HasValue || ExposureTime.Value <= 0) return null;
                double seconds = ExposureTime.Value;

                if (seconds >= 1.0)
                    return Number(seconds, seconds >= 10 ? 0 : 1) + " s";

                double denominator = 1.0 / seconds;
                return "1/" + Number(denominator, denominator < 10 ? 1 : 0) + " s";
            }
        }

        public string ApertureText
        {
            get
            {
                if (!FNumber.HasValue || FNumber.Value <= 0) return null;
                return "f/" + Number(FNumber.Value, 1);
            }
        }

        public string IsoText => Iso.HasValue && Iso.Value > 0
            ? "ISO " + Iso.Value.ToString(CultureInfo.CurrentCulture)
            : null;

        public string FocalText
        {
            get
            {
                if (!FocalLength.HasValue || FocalLength.Value <= 0) return null;
                string text = Number(FocalLength.Value, FocalLength.Value < 10 ? 1 : 0) + " mm";

                if (FocalLength35.HasValue && FocalLength35.Value > 0 &&
                    Math.Abs(FocalLength35.Value - FocalLength.Value) > 0.5)
                    text += $" ({FocalLength35.Value} mm equiv.)";

                return text;
            }
        }

        public string ExposureBiasText
        {
            get
            {
                if (!ExposureBias.HasValue) return null;
                double ev = ExposureBias.Value;
                if (Math.Abs(ev) < 0.005) return "0 EV";
                return (ev > 0 ? "+" : "") + Number(ev, 1) + " EV";
            }
        }

        public string ExposureProgramText => ExposureProgram.HasValue
            ? Lookup(ExposureProgram.Value, ExposureProgramNames)
            : null;

        public string MeteringText => MeteringMode.HasValue
            ? Lookup(MeteringMode.Value, MeteringNames)
            : null;

        public string FlashText
        {
            get
            {
                if (!Flash.HasValue) return null;
                int value = Flash.Value;
                if ((value & 0x20) != 0) return "Sin flash";
                return (value & 0x01) != 0 ? "Disparo" : "No disparo";
            }
        }

        public string WhiteBalanceText
        {
            get
            {
                if (!WhiteBalance.HasValue) return null;
                return WhiteBalance.Value == 0 ? "Automatico" : "Manual";
            }
        }

        public string ColorSpaceText
        {
            get
            {
                if (!ColorSpace.HasValue) return null;
                switch (ColorSpace.Value)
                {
                    case 1: return "sRGB";
                    case 2: return "Adobe RGB";
                    case 0xFFFF: return "Sin calibrar";
                    default: return ColorSpace.Value.ToString(CultureInfo.CurrentCulture);
                }
            }
        }

        public string OrientationText => Lookup(Orientation, OrientationNames);

        public string LocationText
        {
            get
            {
                if (!HasLocation) return null;
                string text = $"{FormatCoordinate(Latitude.Value, "N", "S")}, " +
                              $"{FormatCoordinate(Longitude.Value, "E", "O")}";
                if (Altitude.HasValue)
                    text += $"  ({Number(Altitude.Value, 0)} m)";
                return text;
            }
        }

        /// <summary>Resumen de una linea para la barra de estado y la superposicion de la previa.</summary>
        public string SummaryText
        {
            get
            {
                string[] parts = { ShutterText, ApertureText, IsoText, FocalText };
                var sb = new System.Text.StringBuilder(64);
                foreach (string part in parts)
                {
                    if (IsBlank(part)) continue;
                    if (sb.Length > 0) sb.Append("   ");
                    sb.Append(part);
                }
                return sb.ToString();
            }
        }

        // ---------------------------------------------------------------- auxiliares

        private static readonly string[] ExposureProgramNames =
        {
            "Sin definir", "Manual", "Programa", "Prioridad a la abertura",
            "Prioridad al obturador", "Creativo", "Accion", "Retrato", "Paisaje"
        };

        private static readonly string[] MeteringNames =
        {
            "Desconocido", "Promedio", "Ponderado al centro", "Puntual",
            "Multipuntual", "Matricial", "Parcial"
        };

        private static readonly string[] OrientationNames =
        {
            null, "Normal", "Reflejada en horizontal", "Girada 180 grados",
            "Reflejada en vertical", "Transpuesta", "Girada 90 grados a la derecha",
            "Transversa", "Girada 90 grados a la izquierda"
        };

        private static string Lookup(int index, string[] names)
            => index >= 0 && index < names.Length ? names[index] : null;

        private static string Number(double value, int decimals)
        {
            decimal rounded = (decimal)Math.Round(value, decimals);
            return rounded.ToString("0.################", CultureInfo.CurrentCulture);
        }

        private static string FormatCoordinate(double degrees, string positive, string negative)
        {
            string hemisphere = degrees >= 0 ? positive : negative;
            degrees = Math.Abs(degrees);

            int wholeDegrees = (int)degrees;
            double minutesTotal = (degrees - wholeDegrees) * 60.0;
            int wholeMinutes = (int)minutesTotal;
            double seconds = (minutesTotal - wholeMinutes) * 60.0;

            return $"{wholeDegrees}° {wholeMinutes}' {Number(seconds, 1)}\" {hemisphere}";
        }

        internal static bool IsBlank(string value) => string.IsNullOrEmpty(value) || value.Trim().Length == 0;

        private static string Clean(string value) => value == null ? string.Empty : value.Trim();
    }
}
