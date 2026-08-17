using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Model;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Panel de metadatos: la lista completa, agrupada, pintada a mano.
    ///
    /// Vive plegado al pie de la columna del árbol y sólo se despliega cuando hace
    /// falta. Para el vistazo rápido está el globo emergente
    /// (<see cref="MetadataTip"/>), que comparte con este panel el mismo generador
    /// de filas para que nunca digan cosas distintas.
    ///
    /// La lectura del EXIF ocurre en un hilo aparte: en una unidad de red abrir el
    /// fichero puede costar decenas de milisegundos, y recorrer la carpeta a golpe
    /// de flecha dispararía una lectura por pulsación.
    /// </summary>
    internal sealed class MetadataView : Control
    {
        private readonly WorkQueue _queue = new WorkQueue("exif", 1);
        private readonly VScrollBar _scrollBar;

        private List<MetadataRow> _rows = new List<MetadataRow>();
        private MediaItem _item;

        public MetadataView()
        {
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            BackColor = Theme.PanelBackground;
            TabStop = false;

            _scrollBar = new VScrollBar { Dock = DockStyle.Right, Width = Theme.ScrollBarWidth, Visible = false };
            _scrollBar.ValueChanged += (s, e) => Invalidate();
            Controls.Add(_scrollBar);

            var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false };
            menu.Items.Add("Copiar metadatos", null, (s, e) => CopyToClipboard());
            ContextMenuStrip = menu;
        }

        // ================================================================ contenido

        public void ShowItem(MediaItem item)
        {
            _item = item;
            _rows = MetadataRows.BuildFull(item);
            UpdateScrollBar();
            Invalidate();

            if (item == null || item.Exif != null) return;

            int generation = _queue.BumpGeneration();
            _queue.Submit(item.FilePath, generation, () =>
            {
                item.EnsureExif();
                if (generation != _queue.Generation || !IsHandleCreated || IsDisposed) return;

                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (!ReferenceEquals(item, _item)) return;
                        _rows = MetadataRows.BuildFull(item);
                        UpdateScrollBar();
                        Invalidate();
                    }));
                }
                catch (Exception) { }
            });
        }

        /// <summary>Con varios elementos seleccionados sólo tiene sentido un resumen.</summary>
        public void ShowMultiple(IList<MediaItem> items)
        {
            _item = null;
            _queue.BumpGeneration();
            _rows = MetadataRows.BuildMultiple(items);
            UpdateScrollBar();
            Invalidate();
        }

        public void Clear() => ShowItem(null);

        /// <summary>Rehace las filas sin releer nada: tras cambiar estrellas o etiqueta.</summary>
        public void RefreshRows()
        {
            if (_item == null) return;
            _rows = MetadataRows.BuildFull(_item);
            UpdateScrollBar();
            Invalidate();
        }

        // ================================================================ medida

        private int ContentHeight
        {
            get
            {
                int height = Theme.PanelPadding * 2;
                foreach (MetadataRow row in _rows)
                    height += row.IsGroup ? Theme.RowHeight + Theme.GroupSpacing : Theme.RowHeight;
                return height;
            }
        }

        private void UpdateScrollBar()
        {
            int content = ContentHeight;
            bool needed = content > Height;

            if (_scrollBar.Visible != needed)
            {
                _scrollBar.Visible = needed;
                if (!needed) _scrollBar.Value = 0;
            }
            if (!needed) return;

            _scrollBar.Maximum = Math.Max(0, content - 1);
            _scrollBar.LargeChange = Math.Max(1, Height);
            _scrollBar.SmallChange = Theme.RowHeight;

            int maximum = Math.Max(0, content - Height);
            if (_scrollBar.Value > maximum) _scrollBar.Value = maximum;
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateScrollBar();
        }

        // ================================================================ pintado

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            using (var background = new SolidBrush(Theme.PanelBackground))
                graphics.FillRectangle(background, ClientRectangle);

            if (_rows.Count == 0)
            {
                TextRenderer.DrawText(graphics, "Sin selección", Theme.SmallFont, ClientRectangle,
                    Theme.TextFaint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                return;
            }

            int padding = Theme.PanelPadding;
            int width = ClientSize.Width - (_scrollBar.Visible ? _scrollBar.Width : 0) - padding * 2;
            // La columna de claves se ajusta al ancho disponible: este panel vive en
            // la columna del árbol, que suele ser estrecha, y un reparto fijo dejaría
            // los valores cortados.
            int keyWidth = Math.Max(Theme.Px(58), Math.Min((int)(width * 0.40), Theme.Px(150)));
            int y = padding - (_scrollBar.Visible ? _scrollBar.Value : 0);

            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                                          TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix;

            foreach (MetadataRow row in _rows)
            {
                if (row.IsGroup)
                {
                    y += Theme.GroupSpacing;

                    if (y + Theme.RowHeight > 0 && y < Height)
                    {
                        var groupBounds = new Rectangle(padding, y, width, Theme.RowHeight);
                        TextRenderer.DrawText(graphics, row.Key.ToUpperInvariant(), Theme.SmallFontBold,
                            groupBounds, Theme.Accent, flags);

                        int line = y + Theme.RowHeight - Theme.Px(3);
                        using (var pen = new Pen(Theme.Separator))
                            graphics.DrawLine(pen, padding, line, padding + width, line);
                    }

                    y += Theme.RowHeight;
                    continue;
                }

                if (y + Theme.RowHeight > 0 && y < Height)
                {
                    var keyBounds = new Rectangle(padding, y, keyWidth, Theme.RowHeight);
                    var valueBounds = new Rectangle(padding + keyWidth, y, width - keyWidth, Theme.RowHeight);

                    TextRenderer.DrawText(graphics, row.Key, Theme.SmallFont, keyBounds, Theme.TextFaint, flags);
                    DrawValue(graphics, row, valueBounds, flags);
                }

                y += Theme.RowHeight;
            }
        }

        /// <summary>
        /// Las dos filas de clasificación se dibujan con sus formas reales — la
        /// estrella y la pastilla de color — porque un número o un nombre no se leen
        /// de un vistazo, y de un vistazo es como se usa esto.
        /// </summary>
        private void DrawValue(Graphics graphics, MetadataRow row, Rectangle bounds, TextFormatFlags flags)
        {
            if (_item != null && row.Key == "Calificación")
            {
                int height = Theme.Px(11);
                Glyphs.DrawStars(graphics, new Point(bounds.X, bounds.Y + (bounds.Height - height) / 2),
                                 height, _item.Rating, false);
                return;
            }

            if (_item != null && row.Key == "Etiqueta" && ColorLabels.IsValid(_item.ColorLabel))
            {
                int size = Theme.Px(9);
                var chip = new Rectangle(bounds.X, bounds.Y + (bounds.Height - size) / 2, size, size);
                Glyphs.DrawLabelChip(graphics, chip, _item.ColorLabel);

                TextRenderer.DrawText(graphics, row.Value, Theme.SmallFont,
                    new Rectangle(chip.Right + Theme.Px(6), bounds.Y,
                                  bounds.Width - size - Theme.Px(6), bounds.Height),
                    Theme.Text, flags);
                return;
            }

            TextRenderer.DrawText(graphics, row.Value, Theme.SmallFont, bounds, Theme.Text, flags);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (!_scrollBar.Visible) return;

            int delta = -(e.Delta / 120) * Theme.RowHeight * 3;
            int maximum = Math.Max(0, _scrollBar.Maximum - _scrollBar.LargeChange + 1);
            _scrollBar.Value = Math.Max(0, Math.Min(maximum, _scrollBar.Value + delta));
        }

        // ================================================================ portapapeles

        public void CopyToClipboard()
        {
            if (_rows.Count == 0) return;

            var text = new StringBuilder(512);
            foreach (MetadataRow row in _rows)
            {
                if (row.IsGroup) text.AppendLine().AppendLine("[" + row.Key + "]");
                else text.Append(row.Key).Append(": ").AppendLine(row.Value);
            }

            try { Clipboard.SetText(text.ToString().Trim()); }
            catch (Exception ex) { Log.Error("MetadataView.CopyToClipboard", ex); }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) _queue.Dispose();
            base.Dispose(disposing);
        }
    }
}
