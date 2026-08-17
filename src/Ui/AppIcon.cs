using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Icono de la ventana.
    ///
    /// Se toma del propio ejecutable, donde ya esta incrustado en todos sus tamanos.
    /// Si por lo que sea no se pudiera leer, se dibuja uno equivalente sobre la
    /// marcha: mas vale un icono generado que el rectangulo blanco por omision.
    /// </summary>
    internal static class AppIcon
    {
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool DestroyIcon(IntPtr icon);

        public static Icon Create()
        {
            try
            {
                Icon embedded = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
                if (embedded != null) return embedded;
            }
            catch (Exception) { }

            return Draw(64);
        }

        public static Icon Draw(int size)
        {
            using (Bitmap bitmap = Render(size))
                return ToIcon(bitmap);
        }

        /// <summary>
        /// Una figura cromada surfeando una ola, sobre placa oscura.
        ///
        /// Esta es la unica definicion del icono: <c>build.ps1</c> llama aqui para
        /// generar el <c>.ico</c> multitamano que se incrusta en el ejecutable, de
        /// modo que la marca no esta duplicada en dos sitios que puedan divergir.
        ///
        /// Todo se traza sobre un cuadrado unitario y se multiplica por el tamano,
        /// asi que el dibujo es el mismo a 16 que a 256 pixeles. Lo unico que cambia
        /// con el tamano son los adornos: por debajo de 32 px la estela y el brillo
        /// del casco no aportan nada y se comen la silueta, que es lo unico que a ese
        /// tamano se llega a ver.
        ///
        /// La figura va de trazos gruesos con extremo redondo y no de contornos: a
        /// dieciseis pixeles una linea fina desaparece y una masa se reconoce.
        /// </summary>
        public static Bitmap Render(int size)
        {
            var bitmap = new Bitmap(size, size);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.Clear(Color.Transparent);

                float radius = size * 0.16f;
                using (GraphicsPath plate = RoundedSquare(new RectangleF(0, 0, size - 1, size - 1), radius))
                using (var fill = new LinearGradientBrush(new PointF(0, 0), new PointF(size, size),
                                                          Color.FromArgb(0x17, 0x20, 0x30),
                                                          Color.FromArgb(0x07, 0x0A, 0x11)))
                    graphics.FillPath(fill, plate);

                DrawWave(graphics, size);
                DrawBoard(graphics, size);
                DrawSurfer(graphics, size);
            }
            return bitmap;
        }

        // ---------------------------------------------------------------- la ola

        private static void DrawWave(Graphics graphics, int size)
        {
            using (var wave = new GraphicsPath())
            {
                wave.AddBezier(P(size, -0.02f, 0.90f), P(size, 0.14f, 0.88f),
                               P(size, 0.24f, 0.84f), P(size, 0.36f, 0.79f));
                wave.AddBezier(P(size, 0.36f, 0.79f), P(size, 0.56f, 0.70f),
                               P(size, 0.74f, 0.58f), P(size, 1.02f, 0.52f));
                wave.AddLine(P(size, 1.02f, 0.52f), P(size, 1.02f, 1.02f));
                wave.AddLine(P(size, 1.02f, 1.02f), P(size, -0.02f, 1.02f));
                wave.CloseFigure();

                using (var fill = new LinearGradientBrush(
                           new PointF(0, size * 0.50f), new PointF(0, size * 1.02f),
                           Color.FromArgb(0x3E, 0x7A, 0xB0), Color.FromArgb(0x16, 0x30, 0x4C)))
                    graphics.FillPath(fill, wave);
            }

            // La cresta clara hace que se lea "agua" y no "montana", pero por debajo
            // de 32 px compite con la figura por los mismos pixeles y gana la ola,
            // que es justo lo que no interesa.
            if (size < 32) return;

            using (var crest = new GraphicsPath())
            {
                crest.AddBezier(P(size, -0.02f, 0.90f), P(size, 0.14f, 0.88f),
                                P(size, 0.24f, 0.84f), P(size, 0.36f, 0.79f));
                crest.AddBezier(P(size, 0.36f, 0.79f), P(size, 0.56f, 0.70f),
                                P(size, 0.74f, 0.58f), P(size, 1.02f, 0.52f));

                using (var pen = new Pen(Color.FromArgb(0x9A, 0xCC, 0xF0), size * 0.042f)
                       { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    graphics.DrawPath(pen, crest);
            }
        }

        // ---------------------------------------------------------------- la tabla

        private static void DrawBoard(Graphics graphics, int size)
        {
            var state = graphics.Save();
            try
            {
                // Larga y bien visible por los dos extremos: una tabla que asome sólo
                // bajo los pies no se distingue de una sombra.
                graphics.TranslateTransform(size * 0.495f, size * 0.712f);
                graphics.RotateTransform(-12f);

                // A tamaño diminuto la tabla se ensancha y se alarga. No es capricho:
                // el contorno oscuro que la separa de la figura mide entonces menos de
                // un píxel y desaparece, así que la separación tiene que venir de la
                // masa —una barra clara y gruesa debajo— y no de una línea.
                bool tiny = size < 24;
                float length = size * (tiny ? 0.78f : 0.72f);
                float thickness = size * (tiny ? 0.180f : 0.145f);
                var bounds = new RectangleF(-length / 2f, -thickness / 2f, length, thickness);

                // Una tabla es un ovalo apuntado; el ovalo a secas se lee como pastilla.
                using (var board = new GraphicsPath())
                {
                    board.AddBezier(new PointF(bounds.Left, 0), new PointF(bounds.Left + length * 0.22f, bounds.Top),
                                    new PointF(bounds.Right - length * 0.22f, bounds.Top), new PointF(bounds.Right, 0));
                    board.AddBezier(new PointF(bounds.Right, 0), new PointF(bounds.Right - length * 0.22f, bounds.Bottom),
                                    new PointF(bounds.Left + length * 0.22f, bounds.Bottom), new PointF(bounds.Left, 0));
                    board.CloseFigure();

                    using (var chrome = new LinearGradientBrush(
                               new PointF(0, bounds.Top), new PointF(0, bounds.Bottom),
                               Color.FromArgb(0xF4, 0xF8, 0xFC), Color.FromArgb(0x8C, 0x9C, 0xAE)))
                        graphics.FillPath(chrome, board);

                    // El contorno oscuro es lo que salva la tabla: sin él se funde por
                    // arriba con la figura, que también va clara, y por abajo con la
                    // espuma de la cresta. Con él se lee como una pieza aparte.
                    using (var edge = new Pen(Color.FromArgb(0xBB, 0x06, 0x0A, 0x10),
                                              Math.Max(1f, size * 0.022f)))
                        graphics.DrawPath(edge, board);
                }
            }
            finally
            {
                graphics.Restore(state);
            }
        }

        // ---------------------------------------------------------------- la figura

        private static void DrawSurfer(Graphics graphics, int size)
        {
            // Lo que distingue surfear de correr es la postura: base ancha, rodillas
            // dobladas hacia fuera y brazos casi horizontales. Un muneco con las
            // piernas en tijera y los brazos en aspa se lee como alguien corriendo,
            // por muy plateado que este.
            //
            // Por debajo de 24 px se dibuja la misma figura sin codos ni rodillas y
            // con el trazo mas grueso: a esa escala una articulacion ocupa medio
            // pixel y lo unico que hace es emborronar el contorno.
            bool tiny = size < 24;

            float limb = Math.Max(1.4f, size * (tiny ? 0.098f : 0.072f));
            float trunk = Math.Max(1.8f, size * (tiny ? 0.135f : 0.108f));

            // A tamaño diminuto la figura se encoge y sube: tiene que quedar apoyada
            // sobre la tabla y no encima de ella, o las dos masas claras se sueldan.
            PointF shoulders = P(size, 0.535f, tiny ? 0.352f : 0.372f);
            PointF hips = P(size, 0.500f, tiny ? 0.470f : 0.502f);

            using (var chrome = new LinearGradientBrush(
                       new PointF(size * 0.28f, size * 0.20f), new PointF(size * 0.76f, size * 0.72f),
                       Color.FromArgb(0xFF, 0xFF, 0xFF), Color.FromArgb(0x93, 0xA1, 0xB2)))
            {
                chrome.WrapMode = WrapMode.TileFlipXY;

                using (var body = new Pen(chrome, trunk) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    graphics.DrawLine(body, shoulders, hips);

                using (var pen = new Pen(chrome, limb)
                       { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    if (tiny)
                    {
                        // Los dos brazos de una sola pasada, como una percha.
                        graphics.DrawLine(pen, P(size, 0.275f, 0.368f), P(size, 0.785f, 0.362f));
                        graphics.DrawLine(pen, hips, P(size, 0.355f, 0.612f));
                        graphics.DrawLine(pen, hips, P(size, 0.648f, 0.578f));
                    }
                    else
                    {
                        graphics.DrawLines(pen, new[]
                            { P(size, 0.285f, 0.392f), P(size, 0.402f, 0.352f), shoulders });
                        graphics.DrawLines(pen, new[]
                            { shoulders, P(size, 0.668f, 0.348f), P(size, 0.775f, 0.386f) });

                        graphics.DrawLines(pen, new[]
                            { hips, P(size, 0.400f, 0.582f), P(size, 0.330f, 0.678f) });
                        graphics.DrawLines(pen, new[]
                            { hips, P(size, 0.618f, 0.570f), P(size, 0.668f, 0.640f) });
                    }
                }

                float head = size * (tiny ? 0.165f : 0.145f);
                float headY = size * (tiny ? 0.252f : 0.276f);
                graphics.FillEllipse(chrome, size * 0.545f - head / 2f, headY - head / 2f, head, head);
            }

            // Reflejo en el casco: es lo que convierte "figura gris" en "figura
            // cromada". A tamano pequeno solo ensucia.
            if (size >= 48)
            {
                float glint = size * 0.034f;
                using (var brush = new SolidBrush(Color.FromArgb(0xE0, 0xFF, 0xFF, 0xFF)))
                    graphics.FillEllipse(brush, size * 0.520f, size * 0.272f, glint, glint);
            }
        }

        private static PointF P(int size, float x, float y) => new PointF(x * size, y * size);

        private static GraphicsPath RoundedSquare(RectangleF bounds, float radius)
        {
            var path = new GraphicsPath();
            float diameter = radius * 2;

            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        /// <summary>
        /// <c>GetHicon</c> entrega un handle que hay que liberar a mano; el icono se
        /// clona antes para que sobreviva a su destruccion.
        /// </summary>
        private static Icon ToIcon(Bitmap bitmap)
        {
            IntPtr handle = bitmap.GetHicon();
            try
            {
                using (Icon temporary = Icon.FromHandle(handle))
                    return (Icon)temporary.Clone();
            }
            finally
            {
                DestroyIcon(handle);
            }
        }
    }
}
