using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Cabecera de sección plegable: un clic despliega, otro recoge.
    ///
    /// El triángulo se dibuja como polígono en vez de usar ▸ / ▾ de una tipografía
    /// porque esos glifos no están garantizados y su tamaño óptico varía mucho entre
    /// fuentes; a esta escala se nota.
    /// </summary>
    internal sealed class PanelHeader : Control
    {
        private bool _hot;
        private bool _expanded;

        public PanelHeader(string title)
        {
            Title = title;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = Cursors.Hand;
            TabStop = false;
        }

        public string Title { get; set; }

        /// <summary>Texto secundario a la derecha: recuento, aviso, lo que haga falta.</summary>
        public string Detail { get; set; }

        public bool Expanded
        {
            get => _expanded;
            set
            {
                if (_expanded == value) return;
                _expanded = value;
                Invalidate();
            }
        }

        public event EventHandler Toggled;

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;

            using (var background = new SolidBrush(_hot ? Theme.ButtonHover : Theme.ToolbarBackground))
                graphics.FillRectangle(background, ClientRectangle);

            using (var pen = new Pen(Theme.Separator))
                graphics.DrawLine(pen, 0, 0, Width, 0);

            int inset = Theme.Px(8);
            int arrow = Theme.Px(7);
            int centreY = Height / 2;

            DrawChevron(graphics, new Point(inset, centreY), arrow, _expanded);

            var textBounds = new Rectangle(inset + arrow + Theme.Px(8), 0,
                                           Width - inset * 2 - arrow - Theme.Px(8), Height);

            TextRenderer.DrawText(graphics, Title, Theme.SmallFontBold, textBounds,
                _hot ? Theme.Text : Theme.TextDim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            if (!string.IsNullOrEmpty(Detail))
            {
                TextRenderer.DrawText(graphics, Detail, Theme.SmallFont, textBounds, Theme.TextFaint,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        private static void DrawChevron(Graphics graphics, Point centre, int size, bool pointingDown)
        {
            SmoothingMode previous = graphics.SmoothingMode;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            int half = size / 2;
            PointF[] points = pointingDown
                ? new[]
                {
                    new PointF(centre.X - half, centre.Y - half / 2f),
                    new PointF(centre.X + half, centre.Y - half / 2f),
                    new PointF(centre.X, centre.Y + half)
                }
                : new[]
                {
                    new PointF(centre.X - half / 2f, centre.Y - half),
                    new PointF(centre.X + half, centre.Y),
                    new PointF(centre.X - half / 2f, centre.Y + half)
                };

            using (var brush = new SolidBrush(Theme.TextDim))
                graphics.FillPolygon(brush, points);

            graphics.SmoothingMode = previous;
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            _hot = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            _hot = false;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;

            Expanded = !Expanded;
            Toggled?.Invoke(this, EventArgs.Empty);
        }
    }
}
