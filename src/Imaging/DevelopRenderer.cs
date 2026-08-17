using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using SilverSurfer.Core;
using SilverSurfer.Formats;

namespace SilverSurfer.Imaging
{
    /// <summary>
    /// Aplica los ajustes de revelado del sidecar sobre la vista previa.
    ///
    /// La estrategia es la de siempre en tratamiento de imagen: todo lo que actúa
    /// canal a canal —exposición, contraste, zonas de tono, curvas— se precalcula en
    /// <b>tres tablas de 256 entradas</b>, y luego se recorre la imagen una sola vez.
    /// Un megapíxel son cuatro millones de consultas a tabla en lugar de cuatro
    /// millones de logaritmos y potencias. Sólo la saturación necesita mirar los tres
    /// canales a la vez, y va en la misma pasada.
    ///
    /// Las fórmulas de exposición y de zonas de tono son aproximaciones: Camera Raw
    /// las aplica sobre datos lineales del sensor y aquí se aplican sobre una imagen
    /// ya revelada. Se parecen; no son idénticas. Ver <see cref="DevelopSettings"/>.
    /// </summary>
    internal static class DevelopRenderer
    {
        private static readonly double[] ToLinear = new double[256];
        private static readonly byte[] ToSrgb = new byte[4096];

        static DevelopRenderer()
        {
            for (int i = 0; i < 256; i++)
            {
                double c = i / 255.0;
                ToLinear[i] = c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
            }
            for (int i = 0; i < ToSrgb.Length; i++)
            {
                double c = i / (double)(ToSrgb.Length - 1);
                double s = c <= 0.0031308 ? c * 12.92 : 1.055 * Math.Pow(c, 1 / 2.4) - 0.055;
                ToSrgb[i] = (byte)Math.Max(0, Math.Min(255, Math.Round(s * 255)));
            }
        }

        /// <summary>
        /// Devuelve la imagen revelada. Puede ser el mismo mapa de bits modificado en
        /// el sitio, u otro nuevo si había recorte; en ese caso libera el original.
        /// </summary>
        /// <param name="alreadyDeveloped">
        /// La imagen viene de <see cref="RawDeveloper"/>, que ya aplicó el balance de
        /// blancos y la exposición sobre los datos del sensor. Volver a aplicar aquí
        /// la exposición la duplicaría.
        /// </param>
        public static Bitmap Apply(Bitmap source, DevelopSettings settings, bool alreadyDeveloped = false)
        {
            if (source == null || settings == null || settings.IsIdentity) return source;

            try
            {
                Bitmap image = ApplyGeometry(source, settings);
                ApplyTone(image, settings, alreadyDeveloped);
                return image;
            }
            catch (Exception ex)
            {
                Log.Error("DevelopRenderer.Apply", ex);
                return source;
            }
        }

        // ================================================================ geometría

        private static Bitmap ApplyGeometry(Bitmap source, DevelopSettings settings)
        {
            bool rotates = Math.Abs(settings.CropAngle) > 0.01;
            if (!settings.HasCrop && !rotates) return source;

            Bitmap straightened = rotates ? Rotate(source, -settings.CropAngle) : source;

            if (!settings.HasCrop)
                return straightened;

            var area = Rectangle.FromLTRB(
                (int)Math.Round(settings.CropLeft * straightened.Width),
                (int)Math.Round(settings.CropTop * straightened.Height),
                (int)Math.Round(settings.CropRight * straightened.Width),
                (int)Math.Round(settings.CropBottom * straightened.Height));

            area.Intersect(new Rectangle(0, 0, straightened.Width, straightened.Height));
            if (area.Width <= 0 || area.Height <= 0) return straightened;

            var cropped = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppPArgb);
            using (Graphics graphics = Graphics.FromImage(cropped))
            {
                graphics.CompositingMode = CompositingMode.SourceCopy;
                graphics.DrawImage(straightened, new Rectangle(0, 0, area.Width, area.Height),
                                   area, GraphicsUnit.Pixel);
            }

            straightened.Dispose();
            if (!ReferenceEquals(straightened, source)) source.Dispose();
            return cropped;
        }

        private static Bitmap Rotate(Bitmap source, double degrees)
        {
            var rotated = new Bitmap(source.Width, source.Height, PixelFormat.Format32bppPArgb);
            using (Graphics graphics = Graphics.FromImage(rotated))
            {
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.TranslateTransform(source.Width / 2f, source.Height / 2f);
                graphics.RotateTransform((float)degrees);
                graphics.TranslateTransform(-source.Width / 2f, -source.Height / 2f);
                graphics.DrawImage(source, 0, 0, source.Width, source.Height);
            }
            source.Dispose();
            return rotated;
        }

        // ================================================================ tono

        private static void ApplyTone(Bitmap image, DevelopSettings settings, bool alreadyDeveloped)
        {
            byte[] red = BuildChannel(settings, settings.RedCurve, alreadyDeveloped);
            byte[] green = BuildChannel(settings, settings.GreenCurve, alreadyDeveloped);
            byte[] blue = BuildChannel(settings, settings.BlueCurve, alreadyDeveloped);

            double vibrance = settings.Vibrance / 100.0;
            double saturation = settings.Saturation / 100.0;
            bool needsColour = settings.Grayscale ||
                               Math.Abs(vibrance) > 0.001 || Math.Abs(saturation) > 0.001;

            BitmapData data = image.LockBits(new Rectangle(0, 0, image.Width, image.Height),
                                             ImageLockMode.ReadWrite, PixelFormat.Format32bppPArgb);
            try
            {
                unsafe
                {
                    for (int y = 0; y < image.Height; y++)
                    {
                        byte* row = (byte*)data.Scan0 + (long)y * data.Stride;

                        for (int x = 0; x < image.Width; x++)
                        {
                            byte* pixel = row + x * 4;

                            double b = blue[pixel[0]];
                            double g = green[pixel[1]];
                            double r = red[pixel[2]];

                            if (needsColour)
                            {
                                double luma = 0.2126 * r + 0.7152 * g + 0.0722 * b;

                                if (settings.Grayscale)
                                {
                                    r = g = b = luma;
                                }
                                else
                                {
                                    double factor = 1 + saturation;

                                    if (Math.Abs(vibrance) > 0.001)
                                    {
                                        // La intensidad respeta lo que ya está saturado:
                                        // sube sobre todo los colores apagados.
                                        double maximum = Math.Max(r, Math.Max(g, b));
                                        double minimum = Math.Min(r, Math.Min(g, b));
                                        double current = (maximum - minimum) / 255.0;
                                        factor += vibrance * (1 - current);
                                    }

                                    r = luma + (r - luma) * factor;
                                    g = luma + (g - luma) * factor;
                                    b = luma + (b - luma) * factor;
                                }
                            }

                            pixel[0] = Clamp(b);
                            pixel[1] = Clamp(g);
                            pixel[2] = Clamp(r);
                        }
                    }
                }
            }
            finally
            {
                image.UnlockBits(data);
            }
        }

        private static byte Clamp(double value)
            => value <= 0 ? (byte)0 : (value >= 255 ? (byte)255 : (byte)(value + 0.5));

        // ================================================================ tablas

        /// <summary>
        /// Precalcula la cadena completa de un canal: exposición, zonas de tono,
        /// contraste, curva maestra y curva del canal, en ese orden — el mismo de
        /// Camera Raw.
        /// </summary>
        private static byte[] BuildChannel(DevelopSettings settings, ToneCurve channelCurve,
                                           bool alreadyDeveloped)
        {
            var table = new byte[256];
            double gain = Math.Pow(2, settings.Exposure);

            for (int i = 0; i < 256; i++)
            {
                double v = i / 255.0;

                // La exposición es una ganancia de luz: en lineal, no sobre el valor
                // codificado. Hacerlo mal aclara las sombras el doble de la cuenta.
                if (!alreadyDeveloped && Math.Abs(settings.Exposure) > 0.005)
                {
                    double linear = ToLinear[i] * gain;
                    int index = (int)(Math.Max(0, Math.Min(1, linear)) * (ToSrgb.Length - 1));
                    v = ToSrgb[index] / 255.0;
                }

                v = ApplyRegions(v, settings);
                v = ApplyContrast(v, settings.Contrast / 100.0);

                int index2 = (int)Math.Max(0, Math.Min(255, Math.Round(v * 255)));
                if (settings.Curve != null) index2 = settings.Curve.Table[index2];
                if (channelCurve != null) index2 = channelCurve.Table[index2];

                table[i] = (byte)index2;
            }
            return table;
        }

        /// <summary>
        /// Altas luces, sombras, blancos y negros. Cada control actúa sobre su zona
        /// del rango con un peso que se desvanece hacia el resto, que es lo que evita
        /// el corte visible entre la zona tratada y la que no.
        /// </summary>
        private static double ApplyRegions(double v, DevelopSettings settings)
        {
            if (Math.Abs(settings.Highlights) > 0.5)
                v += settings.Highlights / 100.0 * 0.35 * Weight(v);

            if (Math.Abs(settings.Shadows) > 0.5)
                v += settings.Shadows / 100.0 * 0.35 * Weight(1 - v);

            if (Math.Abs(settings.Whites) > 0.5)
                v += settings.Whites / 100.0 * 0.22 * v;

            if (Math.Abs(settings.Blacks) > 0.5)
                v += settings.Blacks / 100.0 * 0.22 * (1 - v);

            return Math.Max(0, Math.Min(1, v));
        }

        /// <summary>Peso que crece suavemente hacia el extremo alto del rango.</summary>
        private static double Weight(double v)
        {
            double t = Math.Max(0, Math.Min(1, v));
            return t * t * t;
        }

        /// <summary>
        /// Contraste como mezcla hacia una S (o hacia una recta más plana si es
        /// negativo). Multiplicar alrededor del gris medio recorta los extremos;
        /// mezclar hacia una S los conserva.
        /// </summary>
        private static double ApplyContrast(double v, double amount)
        {
            if (Math.Abs(amount) < 0.005) return v;

            double target = amount > 0
                ? v * v * (3 - 2 * v)              // S suave
                : (v - 0.5) / 1.8 + 0.5;           // recta aplanada

            double blend = Math.Min(1, Math.Abs(amount));
            return Math.Max(0, Math.Min(1, v + (target - v) * blend));
        }
    }
}
