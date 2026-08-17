using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Model;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Globo emergente con el resumen de metadatos, tras medio segundo de reposo
    /// del ratón sobre una miniatura o sobre la vista previa.
    ///
    /// Es una ventana propia y no un <c>ToolTip</c> del sistema por dos razones: el
    /// del sistema no admite tema oscuro ni contenido dibujado con libertad, y aquí
    /// hacen falta estrellas y pastillas de color, no sólo texto.
    ///
    /// <b>Nunca roba el foco.</b> Se crea con <c>WS_EX_NOACTIVATE</c> y
    /// <see cref="ShowWithoutActivation"/>: aparecer no debe interrumpir lo que el
    /// usuario esté tecleando, ni cambiar qué control tiene la selección.
    ///
    /// Los metadatos EXIF pueden no estar leídos todavía; se piden en un hilo aparte
    /// y el globo se redimensiona solo cuando llegan.
    /// </summary>
    internal sealed class MetadataTip : Form
    {
        private const int MaxWidth = 460;
        private const int WsExNoActivate = 0x08000000;
        private const int WsExToolWindow = 0x00000080;

        private readonly WorkQueue _queue = new WorkQueue("tip", 1);
        private List<MetadataRow> _rows = new List<MetadataRow>();
        private MediaItem _item;

        public MetadataTip()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            Enabled = false;                  // no recibe ratón: el puntero lo atraviesa
            DoubleBuffered = true;
            BackColor = Theme.PanelBackground;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint, true);
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams parameters = base.CreateParams;
                parameters.ExStyle |= WsExNoActivate | WsExToolWindow;
                return parameters;
            }
        }

        // ================================================================ contenido

        /// <summary>Muestra el globo junto a un punto de pantalla.</summary>
        public void ShowFor(MediaItem item, Point screenPoint)
        {
            if (item == null) { HideTip(); return; }

            _item = item;
            _rows = MetadataRows.BuildCompact(item);

            Measure();
            MoveNear(screenPoint);
            if (!Visible) Show();
            Invalidate();

            if (item.Exif != null) return;

            // Faltan los EXIF: se leen fuera y el globo se rehace al llegar.
            int generation = _queue.BumpGeneration();
            _queue.Submit(item.FilePath, generation, () =>
            {
                item.EnsureExif();
                if (generation != _queue.Generation || !IsHandleCreated || IsDisposed) return;

                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!ReferenceEquals(item, _item) || !Visible) return;
                        _rows = MetadataRows.BuildCompact(item);
                        Measure();
                        Invalidate();
                    }));
                }
                catch (Exception) { }
            });
        }

        public void HideTip()
        {
            _item = null;
            _queue.BumpGeneration();
            if (Visible) Hide();
        }

        // ================================================================ medida

        private int RowHeight => Theme.RowHeight;
        private int Padding2 => Theme.Px(10);
        private int TitleHeight => Theme.Px(22);

        private void Measure()
        {
            int keyWidth = 0, valueWidth = 0;
            foreach (MetadataRow row in _rows)
            {
                keyWidth = Math.Max(keyWidth, TextRenderer.MeasureText(row.Key, Theme.SmallFont).Width);
                valueWidth = Math.Max(valueWidth, TextRenderer.MeasureText(row.Value, Theme.SmallFont).Width);
            }

            int titleWidth = TextRenderer.MeasureText(_item?.FileName ?? string.Empty, Theme.UiFontBold).Width;
            int content = Math.Max(titleWidth, keyWidth + Theme.Px(12) + valueWidth);

            int width = Math.Min(Theme.Px(MaxWidth), content + Padding2 * 2);
            int height = Padding2 * 2 + TitleHeight + _rows.Count * RowHeight;

            if (_item != null && _item.HasRatingOrLabel) height += Theme.Px(18);

            Size = new Size(Math.Max(Theme.Px(180), width), height);
        }

        /// <summary>Junto al puntero, pero siempre dentro de la pantalla.</summary>
        private void MoveNear(Point screenPoint)
        {
            Rectangle screen = Screen.FromPoint(screenPoint).WorkingArea;

            int x = screenPoint.X + Theme.Px(18);
            int y = screenPoint.Y + Theme.Px(22);

            if (x + Width > screen.Right) x = screenPoint.X - Width - Theme.Px(12);
            if (y + Height > screen.Bottom) y = screenPoint.Y - Height - Theme.Px(12);

            Location = new Point(
                Math.Max(screen.Left, Math.Min(screen.Right - Width, x)),
                Math.Max(screen.Top, Math.Min(screen.Bottom - Height, y)));
        }

        // ================================================================ pintado

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;

            using (var background = new SolidBrush(Theme.PanelBackground))
                graphics.FillRectangle(background, ClientRectangle);
            using (var border = new Pen(Theme.Separator))
                graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

            if (_item == null) return;

            int left = Padding2;
            int width = Width - Padding2 * 2;
            int y = Padding2;

            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                          TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

            TextRenderer.DrawText(graphics, _item.FileName, Theme.UiFontBold,
                new Rectangle(left, y, width, TitleHeight), Theme.Text, flags);
            y += TitleHeight;

            if (_item.HasRatingOrLabel)
            {
                int glyphHeight = Theme.Px(11);
                int x = left;

                if (_item.Rating > 0)
                {
                    Glyphs.DrawStars(graphics, new Point(x, y + Theme.Px(2)), glyphHeight, _item.Rating, false);
                    x += Glyphs.StarsWidth(glyphHeight) + Theme.Px(10);
                }

                if (ColorLabels.IsValid(_item.ColorLabel))
                {
                    var chip = new Rectangle(x, y + Theme.Px(3), Theme.Px(9), Theme.Px(9));
                    Glyphs.DrawLabelChip(graphics, chip, _item.ColorLabel);

                    TextRenderer.DrawText(graphics, ColorLabels.Meaning(_item.ColorLabel), Theme.SmallFont,
                        new Rectangle(chip.Right + Theme.Px(5), y, width - (chip.Right - left), Theme.Px(16)),
                        Theme.TextDim, flags);
                }
                y += Theme.Px(18);
            }

            int keyColumn = Math.Max(Theme.Px(64), (int)(width * 0.34));
            foreach (MetadataRow row in _rows)
            {
                TextRenderer.DrawText(graphics, row.Key, Theme.SmallFont,
                    new Rectangle(left, y, keyColumn, RowHeight), Theme.TextFaint, flags);

                TextRenderer.DrawText(graphics, row.Value, Theme.SmallFont,
                    new Rectangle(left + keyColumn, y, width - keyColumn, RowHeight), Theme.Text, flags);

                y += RowHeight;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _queue.Dispose();
            base.Dispose(disposing);
        }
    }
}
