using System.Drawing;

namespace SilverSurfer.Imaging
{
    /// <summary>
    /// Traduce la etiqueta EXIF de orientacion a una transformacion de GDI+.
    ///
    /// Ni WIC ni GDI+ giran solos: la etiqueta describe como sostenia la camara el
    /// fotografo, y aplicarla es responsabilidad de quien muestra la imagen.
    ///
    /// Se aplica <b>una sola vez</b>, sobre el mapa de bits ya decodificado. Se
    /// comprobo con los DNG del usuario que las vistas previas embebidas se guardan
    /// sin girar (dieciseis fotos verticales, dieciseis previas apaisadas), de modo
    /// que la etiqueta del contenedor es la unica fuente de verdad.
    /// </summary>
    internal static class Orientation
    {
        public const int Normal = 1;

        /// <summary>Las orientaciones 5 a 8 intercambian ancho y alto.</summary>
        public static bool SwapsAxes(int exifOrientation)
            => exifOrientation >= 5 && exifOrientation <= 8;

        public static RotateFlipType ToRotateFlip(int exifOrientation)
        {
            switch (exifOrientation)
            {
                case 2: return RotateFlipType.RotateNoneFlipX;    // espejo horizontal
                case 3: return RotateFlipType.Rotate180FlipNone;
                case 4: return RotateFlipType.RotateNoneFlipY;    // espejo vertical
                case 5: return RotateFlipType.Rotate90FlipX;
                case 6: return RotateFlipType.Rotate90FlipNone;   // camara girada a la derecha
                case 7: return RotateFlipType.Rotate270FlipX;
                case 8: return RotateFlipType.Rotate270FlipNone;  // camara girada a la izquierda
                default: return RotateFlipType.RotateNoneFlipNone;
            }
        }

        public static void Apply(Bitmap bitmap, int exifOrientation)
        {
            if (bitmap == null) return;

            RotateFlipType transform = ToRotateFlip(exifOrientation);
            if (transform != RotateFlipType.RotateNoneFlipNone)
                bitmap.RotateFlip(transform);
        }

        /// <summary>
        /// Aplica la orientacion salvo que la imagen ya venga girada.
        ///
        /// Hace falta para el codec RAW del sistema, que a diferencia de las vistas
        /// previas embebidas si endereza la imagen por su cuenta en algunas camaras.
        /// La comprobacion es geometrica: si la etiqueta dice "girala" y la imagen ya
        /// tiene la proporcion contraria a la del sensor, es que el trabajo ya esta hecho.
        /// </summary>
        public static void ApplyUnlessAlreadyUpright(Bitmap bitmap, int exifOrientation,
                                                     int sensorWidth, int sensorHeight)
        {
            if (bitmap == null || exifOrientation == Normal) return;

            if (SwapsAxes(exifOrientation) && sensorWidth > 0 && sensorHeight > 0)
            {
                bool sensorIsLandscape = sensorWidth >= sensorHeight;
                bool imageIsLandscape = bitmap.Width >= bitmap.Height;
                if (sensorIsLandscape != imageIsLandscape) return;
            }

            Apply(bitmap, exifOrientation);
        }
    }
}
