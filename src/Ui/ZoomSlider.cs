using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Deslizador de tamano de miniatura.
    ///
    /// Se pinta a mano en lugar de usar <c>TrackBar</c>, que es un control nativo de
    /// comctl32 sin tema oscuro: en una barra de herramientas oscura aparece como un
    /// rectangulo gris claro. Treinta lineas de pintado evitan esa cicatriz.
    /// </summary>
    internal sealed class ZoomSlider : Control
    {
        private int _minimum = 96;
        private int _maximum = 512;
        private int _value = 180;
        private bool _dragging;

        public ZoomSlider()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            Cursor = Cursors.Hand;
        }

        public event EventHandler ValueChanged;

        public int Minimum
        {
            get => _minimum;
            set { _minimum = value; Value = _value; }
        }

        public int Maximum
        {
            get => _maximum;
            set { _maximum = value; Value = _value; }
        }

        public int Value
        {
            get => _value;
            set
            {
                int clamped = Math.Max(_minimum, Math.Min(_maximum, value));
                if (clamped == _value) return;

                _value = clamped;
                Invalidate();
                ValueChanged?.Invoke(this, EventArgs.Empty);
            }
        }

        /// <summary>Ajusta el valor sin disparar el evento. Para sincronizar desde fuera.</summary>
        public void SetValueSilently(int value)
        {
            _value = Math.Max(_minimum, Math.Min(_maximum, value));
            Invalidate();
        }

        private int KnobRadius => Theme.Px(5);

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using (var background = new SolidBrush(Theme.ToolbarBackground))
                graphics.FillRectangle(background, ClientRectangle);

            int radius = KnobRadius;
            int centreY = Height / 2;
            int left = radius;
            int right = Width - radius;
            if (right <= left) return;

            int knobX = left + (int)Math.Round((right - left) * Fraction);

            using (var track = new Pen(Theme.InputBorder, Theme.Px(2)))
                graphics.DrawLine(track, left, centreY, right, centreY);

            using (var filled = new Pen(Theme.AccentDim, Theme.Px(2)))
                graphics.DrawLine(filled, left, centreY, knobX, centreY);

            using (var knob = new SolidBrush(_dragging ? Theme.Accent : Theme.Text))
                graphics.FillEllipse(knob, knobX - radius, centreY - radius, radius * 2, radius * 2);
        }

        private double Fraction => _maximum <= _minimum
            ? 0
            : (double)(_value - _minimum) / (_maximum - _minimum);

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;

            _dragging = true;
            Capture = true;
            SetFromPosition(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (_dragging) SetFromPosition(e.X);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_dragging) return;

            _dragging = false;
            Capture = false;
            Invalidate();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Value += Math.Sign(e.Delta) * Theme.Px(16);
        }

        private void SetFromPosition(int x)
        {
            int radius = KnobRadius;
            int left = radius;
            int right = Width - radius;
            if (right <= left) return;

            double fraction = (double)(x - left) / (right - left);
            fraction = Math.Max(0, Math.Min(1, fraction));
            Value = _minimum + (int)Math.Round(fraction * (_maximum - _minimum));
        }
    }
}
