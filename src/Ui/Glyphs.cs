using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using SilverSurfer.Core;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Estrellas y pastillas de color, dibujadas a mano.
    ///
    /// Se trazan como polígonos en vez de usar el carácter ★ de una tipografía: a
    /// dieciséis píxeles el glifo de Segoe UI se emborrona y no se distingue una
    /// estrella llena de una vacía, que es justo lo único que importa. Además así se
    /// puede ajustar el grosor del contorno a la densidad de pantalla.
    /// </summary>
    internal static class Glyphs
    {
        /// <summary>Ancho que ocuparán cinco estrellas de la altura indicada.</summary>
        public static int StarsWidth(int height) => height * Ratings.Max + Theme.Px(2) * (Ratings.Max - 1);

        /// <summary>
        /// Cinco estrellas, las <paramref name="rating"/> primeras rellenas.
        /// Si <paramref name="onlyFilled"/>, las vacías no se dibujan — es lo que
        /// quiere la rejilla, donde una hilera de estrellas huecas en cada celda
        /// sería ruido puro.
        /// </summary>
        public static void DrawStars(Graphics graphics, Point origin, int height, int rating, bool onlyFilled)
        {
            if (height < 4) return;

            int count = onlyFilled ? Ratings.Clamp(rating) : Ratings.Max;
            if (count <= 0) return;

            SmoothingMode previous = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            int step = height + Theme.Px(2);
            using (var filled = new SolidBrush(Theme.StarFilled))
            using (var empty = new SolidBrush(Theme.StarEmpty))
            {
                for (int i = 0; i < count; i++)
                {
                    PointF[] points = StarPoints(origin.X + i * step, origin.Y, height);
                    graphics.FillPolygon(i < rating ? filled : empty, points);
                }
            }

            graphics.SmoothingMode = previous;
        }

        /// <summary>Estrella de cinco puntas inscrita en un cuadrado.</summary>
        private static PointF[] StarPoints(float left, float top, float size)
        {
            float centreX = left + size / 2f;
            float centreY = top + size / 2f;
            float outer = size / 2f;
            float inner = outer * 0.42f;

            var points = new PointF[10];
            for (int i = 0; i < 10; i++)
            {
                double angle = (-90 + i * 36) * Math.PI / 180.0;
                float radius = (i % 2 == 0) ? outer : inner;
                points[i] = new PointF(
                    centreX + (float)(Math.Cos(angle) * radius),
                    centreY + (float)(Math.Sin(angle) * radius));
            }
            return points;
        }

        /// <summary>Pastilla redondeada con el color de la etiqueta.</summary>
        public static void DrawLabelChip(Graphics graphics, Rectangle bounds, int label)
        {
            if (!ColorLabels.IsValid(label) || bounds.Width <= 0 || bounds.Height <= 0) return;

            SmoothingMode previous = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            int radius = Math.Max(Theme.Px(2), bounds.Height / 2);
            using (GraphicsPath path = RoundedRectangle(bounds, radius))
            using (var brush = new SolidBrush(Theme.LabelColor(label)))
            {
                graphics.FillPath(brush, path);

                if (Theme.LabelNeedsOutline(label))
                {
                    using (var pen = new Pen(Theme.Blend(Theme.LabelColor(label), Theme.TextDim, 0.55f)))
                        graphics.DrawPath(pen, path);
                }
            }

            graphics.SmoothingMode = previous;
        }

        /// <summary>
        /// Icono de recargar: arco casi cerrado con punta de flecha.
        ///
        /// Se dibuja en vez de incrustar un mapa de bits para que salga nítido a
        /// cualquier densidad de pantalla —un PNG de 16 px se ve borroso al 150 %— y
        /// para que herede el color del tema sin tener que mantener dos versiones.
        /// </summary>
        public static Bitmap RefreshIcon(int size, Color color)
        {
            var bitmap = new Bitmap(size, size);

            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);

                float thickness = Math.Max(1.5f, size * 0.115f);

                // La punta de flecha se sale del arco, así que hay que dejarle sitio:
                // el círculo se encoge lo justo para que quepa dentro del icono.
                float head = Math.Max(thickness * 2.7f, size * 0.30f);
                float margin = head * 0.42f;
                var circle = new RectangleF(margin, margin, size - margin * 2, size - margin * 2);

                // Hueco amplio y punta grande: a dieciséis píxeles, un arco casi
                // cerrado con una flecha diminuta se lee como una simple «c».
                const float start = 40f;
                const float sweep = 250f;

                using (var pen = new Pen(color, thickness) { StartCap = LineCap.Round, EndCap = LineCap.Flat })
                    graphics.DrawArc(pen, circle, start, sweep);

                DrawArrowHead(graphics, circle, start + sweep, head, color);
            }
            return bitmap;
        }

        /// <summary>
        /// Icono de claro/oscuro: un círculo con la mitad rellena.
        ///
        /// Es la figura que usa medio mundo para esto, y no por casualidad: dice
        /// «dos caras de lo mismo» sin depender de ningún idioma ni de ninguna
        /// metáfora que haya que aprender. Un sol y una luna ocuparían el doble de
        /// trazos y a dieciséis píxeles se convierten en dos manchas parecidas.
        ///
        /// La mitad llena cambia de lado con el modo, así que el botón también dice
        /// dónde estás y no sólo qué hace.
        /// </summary>
        public static Bitmap AppearanceIcon(int size, Color color, bool dark)
        {
            var bitmap = new Bitmap(size, size);

            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);

                float thickness = Math.Max(1.5f, size * 0.115f);
                float margin = thickness;
                var circle = new RectangleF(margin, margin,
                                            size - margin * 2 - 1, size - margin * 2 - 1);

                // En GDI+ el cero está a las tres y los grados crecen hacia abajo:
                // 90° con 180° de recorrido es la mitad izquierda.
                float start = dark ? 270f : 90f;

                using (var brush = new SolidBrush(color))
                    graphics.FillPie(brush, circle.X, circle.Y, circle.Width, circle.Height, start, 180f);

                using (var pen = new Pen(color, thickness))
                    graphics.DrawEllipse(pen, circle);
            }
            return bitmap;
        }

        /// <summary>Punta de flecha tangente al arco, en el ángulo indicado.</summary>
        private static void DrawArrowHead(Graphics graphics, RectangleF circle, float degrees,
                                          float length, Color color)
        {
            float centreX = circle.X + circle.Width / 2f;
            float centreY = circle.Y + circle.Height / 2f;
            float radius = circle.Width / 2f;

            double angle = degrees * Math.PI / 180.0;
            var tip = new PointF(centreX + (float)(Math.Cos(angle) * radius),
                                 centreY + (float)(Math.Sin(angle) * radius));

            // Tangente del arco en sentido horario, y su perpendicular.
            var along = new PointF(-(float)Math.Sin(angle), (float)Math.Cos(angle));
            var across = new PointF(-along.Y, along.X);

            float reach = length * 0.62f;
            float half = length * 0.50f;

            var points = new[]
            {
                new PointF(tip.X + along.X * reach, tip.Y + along.Y * reach),
                new PointF(tip.X - along.X * reach * 0.35f + across.X * half,
                           tip.Y - along.Y * reach * 0.35f + across.Y * half),
                new PointF(tip.X - along.X * reach * 0.35f - across.X * half,
                           tip.Y - along.Y * reach * 0.35f - across.Y * half)
            };

            using (var brush = new SolidBrush(color))
                graphics.FillPolygon(brush, points);
        }

        public static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0 || bounds.Width <= radius * 2 || bounds.Height <= radius * 2)
            {
                path.AddRectangle(bounds);
                return path;
            }

            int diameter = radius * 2;
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter - 1, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter - 1, bounds.Bottom - diameter - 1, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter - 1, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
