using System;
using System.Drawing;
using System.Windows.Forms;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Divisor arrastrable entre paneles.
    ///
    /// Se escribe en vez de usar <c>SplitContainer</c> porque aquel impone su propia
    /// jerarquia de paneles y su propio pintado, y aqui la disposicion la decide
    /// <see cref="MainForm"/> en una sola pasada. Este control solo informa de
    /// cuanto se ha arrastrado; quien decide que hacer con ese numero es el
    /// contenedor. Cincuenta lineas a cambio de control total sobre el trazado.
    /// </summary>
    internal sealed class SplitterBar : Control
    {
        private bool _dragging;
        private int _originScreen;
        private bool _hot;

        public SplitterBar(bool vertical)
        {
            Vertical = vertical;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            Cursor = vertical ? Cursors.SizeWE : Cursors.SizeNS;
            TabStop = false;
        }

        /// <summary>Un divisor vertical separa columnas y se arrastra en horizontal.</summary>
        public bool Vertical { get; }

        /// <summary>Desplazamiento en pixeles desde el ultimo aviso.</summary>
        public event EventHandler<int> Moved;

        protected override void OnPaint(PaintEventArgs e)
        {
            using (var brush = new SolidBrush(_hot || _dragging ? Theme.SplitterHover : Theme.WindowBackground))
                e.Graphics.FillRectangle(brush, ClientRectangle);

            using (var pen = new Pen(Theme.Separator))
            {
                if (Vertical)
                {
                    int x = Width / 2;
                    e.Graphics.DrawLine(pen, x, 0, x, Height);
                }
                else
                {
                    int y = Height / 2;
                    e.Graphics.DrawLine(pen, 0, y, Width, y);
                }
            }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            _dragging = true;
            _originScreen = CurrentScreenPosition();
            Capture = true;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!_dragging) return;

            int position = CurrentScreenPosition();
            int delta = position - _originScreen;
            if (delta == 0) return;

            _originScreen = position;
            Moved?.Invoke(this, delta);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;

            _dragging = false;
            Capture = false;
            Invalidate();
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

        /// <summary>
        /// Se mide en coordenadas de pantalla, no del control: al arrastrar, el
        /// propio divisor se mueve bajo el raton y las coordenadas locales darian
        /// un desplazamiento que se retroalimenta.
        /// </summary>
        private int CurrentScreenPosition()
        {
            Point cursor = Control.MousePosition;
            return Vertical ? cursor.X : cursor.Y;
        }
    }
}
