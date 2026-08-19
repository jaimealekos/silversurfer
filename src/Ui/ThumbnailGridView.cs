using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Imaging;
using SilverSurfer.Model;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Rejilla de miniaturas virtual y pintada a mano.
    ///
    /// Virtual quiere decir dos cosas, y las dos importan:
    /// <list type="number">
    /// <item>No hay un control por foto. Cinco mil fotos serian cinco mil ventanas
    /// de Windows, y eso no lo sostiene ningun sistema. Aqui hay <b>un</b> control
    /// que pinta rectangulos.</item>
    /// <item>Solo se pinta y solo se decodifica lo que cae dentro del area visible,
    /// mas un margen de anticipacion.</item>
    /// </list>
    ///
    /// El pintado no bloquea jamas: si una miniatura aun no esta, se dibuja su hueco
    /// y se sigue. La imagen aparece cuando llega, sin que el desplazamiento se
    /// entere.
    /// </summary>
    internal sealed class ThumbnailGridView : Control
    {
        /// <summary>Reposo del ratón antes de mostrar el resumen de metadatos.</summary>
        private const int HoverDelayMs = 500;

        private readonly ThumbnailProvider _thumbnails;
        private readonly VScrollBar _scrollBar;
        private readonly Dictionary<MediaItem, int> _indexOf = new Dictionary<MediaItem, int>();
        private readonly Timer _repaintTimer;
        private readonly Timer _hoverTimer;
        private readonly TextBox _renameBox;

        private int _renamingIndex = -1;

        private FolderModel _folder = FolderModel.Empty;
        private int _thumbnailSize = 180;
        private bool _showFileNames = true;
        private bool _loading;

        // disposicion calculada
        private int _columns = 1;
        private int _cellWidth, _cellHeight, _leftMargin;

        /// <summary>
        /// Rutas de un Ctrl+X todavía sin pegar. Se pintan desvaídas, como en el
        /// Explorador: cortar no mueve nada hasta que se pega, así que sin esa marca
        /// la orden no tendría ningún efecto visible y parecería que no ha hecho nada.
        /// </summary>
        private HashSet<string> _cut;

        // interaccion
        private int _hotIndex = -1;
        private int _lastRequestedFirst = -1, _lastRequestedLast = -1;
        private bool _marqueeActive;
        private Point _marqueeOrigin;
        private Rectangle _marquee;
        private bool _pendingRepaint;

        public ThumbnailGridView(ThumbnailProvider thumbnails)
        {
            _thumbnails = thumbnails;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.Selectable | ControlStyles.ResizeRedraw, true);
            TabStop = true;
            BackColor = Theme.GridBackground;

            _scrollBar = new VScrollBar { Dock = DockStyle.Right, Width = Theme.ScrollBarWidth, Visible = false };
            _scrollBar.ValueChanged += (s, e) => { UpdateHotIndex(PointToClient(MousePosition)); Invalidate(); };
            Controls.Add(_scrollBar);

            // Las miniaturas llegan a rafagas; repintar en cada una desperdicia
            // trabajo. Se agrupan en un solo repintado cada pocos milisegundos.
            _repaintTimer = new Timer { Interval = 40 };
            _repaintTimer.Tick += (s, e) =>
            {
                _repaintTimer.Stop();
                if (!_pendingRepaint) return;
                _pendingRepaint = false;
                Invalidate();
            };

            // El globo de metadatos aparece cuando el ratón lleva medio segundo
            // quieto, no cuando entra en la celda: si no, recorrer la rejilla con el
            // puntero dispararía una cascada de globos.
            _hoverTimer = new Timer { Interval = HoverDelayMs };
            _hoverTimer.Tick += (s, e) =>
            {
                _hoverTimer.Stop();
                MediaItem item = _folder[_hotIndex];
                if (item != null && ClientRectangle.Contains(PointToClient(MousePosition)))
                    TipRequested?.Invoke(this, item);
            };

            _renameBox = new TextBox
            {
                Visible = false,
                BorderStyle = BorderStyle.FixedSingle,
                BackColor = Theme.InputBackground,
                ForeColor = Theme.Text,
                Font = Theme.SmallFont,
                TextAlign = HorizontalAlignment.Center
            };
            _renameBox.KeyDown += OnRenameKeyDown;
            _renameBox.LostFocus += (s, e) => CommitRename();
            Controls.Add(_renameBox);

            Selection = new Selection();
            Selection.Changed += (s, e) => SelectionChanged?.Invoke(this, EventArgs.Empty);
        }

        // ================================================================ estado

        public Selection Selection { get; }

        public FolderModel Folder => _folder;

        public bool IsLoading
        {
            get => _loading;
            set { if (_loading == value) return; _loading = value; Invalidate(); }
        }

        public int ThumbnailSize
        {
            get => _thumbnailSize;
            set
            {
                int clamped = Math.Max(Core.Settings.MinThumbnailSize,
                                       Math.Min(Core.Settings.MaxThumbnailSize, value));
                if (_thumbnailSize == clamped) return;

                _thumbnailSize = clamped;
                ResetRequestWindow();
                RelayoutPreservingFocus();
            }
        }

        public bool ShowFileNames
        {
            get => _showFileNames;
            set { if (_showFileNames == value) return; _showFileNames = value; RelayoutPreservingFocus(); }
        }

        public MediaItem FocusedItem => _folder[Selection.Focus];

        public event EventHandler SelectionChanged;
        public event EventHandler<MediaItem> ItemActivated;
        /// <summary>Control+rueda: el usuario pide otro tamano de celda.</summary>
        public event EventHandler<int> ThumbnailSizeChangeRequested;

        /// <summary>El ratón lleva medio segundo quieto sobre un elemento.</summary>
        public event EventHandler<MediaItem> TipRequested;
        /// <summary>Cualquier cosa que deba hacer desaparecer el globo.</summary>
        public event EventHandler TipDismissed;

        private void DismissTip()
        {
            _hoverTimer.Stop();
            TipDismissed?.Invoke(this, EventArgs.Empty);
        }

        private void RestartHover()
        {
            _hoverTimer.Stop();
            _hoverTimer.Start();
        }

        // ================================================================ contenido

        public void SetFolder(FolderModel folder)
        {
            CancelRename();
            DismissTip();
            _folder = folder ?? FolderModel.Empty;

            _indexOf.Clear();
            for (int i = 0; i < _folder.Count; i++) _indexOf[_folder.Items[i]] = i;

            Selection.Reset();
            _hotIndex = -1;
            _scrollBar.Value = 0;
            ResetRequestWindow();

            UpdateLayout();
            Invalidate();
        }

        /// <summary>Reordena conservando la seleccion por ruta.</summary>
        public void Resort(Core.SortField field, bool ascending)
        {
            MediaItem focused = FocusedItem;
            var selectedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (int index in Selection.Indices)
            {
                MediaItem item = _folder[index];
                if (item != null) selectedPaths.Add(item.FilePath);
            }

            _folder.Sort(field, ascending);

            _indexOf.Clear();
            for (int i = 0; i < _folder.Count; i++) _indexOf[_folder.Items[i]] = i;

            var restored = new List<int>(selectedPaths.Count);
            foreach (KeyValuePair<MediaItem, int> entry in _indexOf)
                if (selectedPaths.Contains(entry.Key.FilePath))
                    restored.Add(entry.Value);

            int newFocus = focused != null && _indexOf.TryGetValue(focused, out int focusIndex) ? focusIndex : -1;
            Selection.Replace(restored, newFocus, newFocus);
            if (newFocus >= 0) EnsureVisible(newFocus);

            ResetRequestWindow();
            Invalidate();
        }

        /// <summary>Una miniatura ha llegado; se agenda el repintado agrupado.</summary>
        public void NotifyThumbnailReady(MediaItem item)
        {
            if (item == null) return;

            _pendingRepaint = true;
            if (!_repaintTimer.Enabled) _repaintTimer.Start();
        }

        /// <summary>
        /// Marca —o desmarca, con null— las fotos que esperan a que se peguen en
        /// otro sitio. No se borra al cambiar de carpeta: al volver a la de origen
        /// el corte sigue pendiente, y ahí es justamente donde hay que verlo.
        /// </summary>
        public void SetCutMarks(ICollection<string> paths)
        {
            if (_cut == null && (paths == null || paths.Count == 0)) return;

            _cut = paths != null && paths.Count > 0
                ? new HashSet<string>(paths, StringComparer.OrdinalIgnoreCase)
                : null;
            Invalidate();
        }

        public List<MediaItem> SelectedItems()
        {
            var items = new List<MediaItem>(Selection.Count);
            foreach (int index in Selection.OrderedIndices())
            {
                MediaItem item = _folder[index];
                if (item != null) items.Add(item);
            }
            return items;
        }

        public void SelectAll() => Selection.SelectAll(_folder.Count);

        // ================================================================ disposicion

        private int ViewportWidth => Math.Max(1, ClientSize.Width - (_scrollBar.Visible ? _scrollBar.Width : 0));
        private int ViewportHeight => Math.Max(1, ClientSize.Height);
        private int ScrollOffset => _scrollBar.Visible ? _scrollBar.Value : 0;

        private void UpdateLayout()
        {
            int gap = Theme.CellGap;
            _cellWidth = _thumbnailSize + Theme.CellPadding * 2;
            _cellHeight = _thumbnailSize + Theme.CellPadding * 2
                        + (_showFileNames ? Theme.CellLabelHeight : Theme.CellRatingHeight);

            int available = Math.Max(1, ClientSize.Width - Theme.ScrollBarWidth);
            _columns = Math.Max(1, (available - gap) / (_cellWidth + gap));

            int rows = _folder.Count == 0 ? 0 : (_folder.Count + _columns - 1) / _columns;
            int contentHeight = rows * (_cellHeight + gap) + gap;

            bool needsScrollBar = contentHeight > ClientSize.Height;
            if (_scrollBar.Visible != needsScrollBar)
            {
                _scrollBar.Visible = needsScrollBar;
                if (!needsScrollBar) _scrollBar.Value = 0;
            }

            if (needsScrollBar)
            {
                _scrollBar.Width = Theme.ScrollBarWidth;
                _scrollBar.LargeChange = Math.Max(1, ViewportHeight);
                _scrollBar.SmallChange = Math.Max(1, _cellHeight / 3);
                // WinForms no permite llegar a Maximum: el tope real es Maximum - LargeChange + 1.
                _scrollBar.Maximum = Math.Max(0, contentHeight - 1);
                if (_scrollBar.Value > Math.Max(0, contentHeight - ViewportHeight))
                    _scrollBar.Value = Math.Max(0, contentHeight - ViewportHeight);
            }

            int used = _columns * (_cellWidth + gap) + gap;
            _leftMargin = Math.Max(0, (ViewportWidth - used) / 2);
        }

        private void RelayoutPreservingFocus()
        {
            int focus = Selection.Focus;
            UpdateLayout();
            if (focus >= 0) EnsureVisible(focus);
            Invalidate();
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            UpdateLayout();
            ResetRequestWindow();
        }

        private Rectangle CellBounds(int index)
        {
            int gap = Theme.CellGap;
            int row = index / _columns;
            int column = index % _columns;

            return new Rectangle(
                _leftMargin + gap + column * (_cellWidth + gap),
                gap + row * (_cellHeight + gap) - ScrollOffset,
                _cellWidth,
                _cellHeight);
        }

        private int FirstVisibleIndex()
        {
            int row = Math.Max(0, (ScrollOffset - Theme.CellGap) / (_cellHeight + Theme.CellGap));
            return row * _columns;
        }

        private int LastVisibleIndex()
        {
            int row = (ScrollOffset + ViewportHeight) / (_cellHeight + Theme.CellGap);
            return Math.Min(_folder.Count - 1, (row + 1) * _columns + _columns - 1);
        }

        private int IndexAt(Point location)
        {
            if (_folder.Count == 0) return -1;

            int gap = Theme.CellGap;
            int y = location.Y + ScrollOffset - gap;
            int x = location.X - _leftMargin - gap;
            if (x < 0 || y < 0) return -1;

            int row = y / (_cellHeight + gap);
            int column = x / (_cellWidth + gap);
            if (column >= _columns) return -1;

            // Descartar los huecos entre celdas: pulsar ahi es pulsar el fondo.
            if (y % (_cellHeight + gap) >= _cellHeight) return -1;
            if (x % (_cellWidth + gap) >= _cellWidth) return -1;

            int index = row * _columns + column;
            return index >= 0 && index < _folder.Count ? index : -1;
        }

        public void EnsureVisible(int index)
        {
            if (index < 0 || index >= _folder.Count || !_scrollBar.Visible) return;

            Rectangle bounds = CellBounds(index);
            int delta = 0;

            if (bounds.Top < 0) delta = bounds.Top - Theme.CellGap;
            else if (bounds.Bottom > ViewportHeight) delta = bounds.Bottom - ViewportHeight + Theme.CellGap;
            if (delta == 0) return;

            int maximum = Math.Max(0, _scrollBar.Maximum - _scrollBar.LargeChange + 1);
            _scrollBar.Value = Math.Max(0, Math.Min(maximum, _scrollBar.Value + delta));
        }

        // ================================================================ pintado

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            using (var background = new SolidBrush(Theme.GridBackground))
                graphics.FillRectangle(background, ClientRectangle);

            if (_loading) { DrawCentredMessage(graphics, "Leyendo carpeta…"); return; }
            if (_folder.Count == 0)
            {
                DrawCentredMessage(graphics, string.IsNullOrEmpty(_folder.Directory)
                    ? "Elige una carpeta en el árbol de la izquierda"
                    : "Esta carpeta no contiene imágenes");
                return;
            }

            UpdateLayout();

            int first = FirstVisibleIndex();
            int last = LastVisibleIndex();
            bool focused = Focused;

            graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
            graphics.PixelOffsetMode = PixelOffsetMode.Half;

            for (int index = first; index <= last; index++)
            {
                Rectangle bounds = CellBounds(index);
                if (bounds.Bottom < e.ClipRectangle.Top || bounds.Top > e.ClipRectangle.Bottom) continue;
                DrawCell(graphics, index, bounds, focused);
            }

            if (_marqueeActive) DrawMarquee(graphics);

            RequestVisibleThumbnails(first, last);
        }

        private void DrawCell(Graphics graphics, int index, Rectangle bounds, bool controlFocused)
        {
            MediaItem item = _folder.Items[index];
            bool selected = Selection.Contains(index);
            bool hot = index == _hotIndex;

            DrawCellSurface(graphics, bounds, selected, hot, controlFocused);

            Rectangle imageArea = new Rectangle(
                bounds.X + Theme.CellPadding,
                bounds.Y + Theme.CellPadding,
                bounds.Width - Theme.CellPadding * 2,
                _thumbnailSize);

            DrawThumbnail(graphics, item, imageArea, selected);

            if (item.IsRaw) DrawBadge(graphics, item, imageArea);

            // Un velo del color de la casilla: la foto cortada se ve, pero apagada.
            if (_cut != null && _cut.Contains(item.FilePath))
                using (var veil = new SolidBrush(Color.FromArgb(150, Theme.CellBackground)))
                    graphics.FillRectangle(veil, imageArea);

            DrawSelectionMark(graphics, bounds, selected, controlFocused);

            int ratingTop = imageArea.Bottom + Theme.Px(3);

            if (_showFileNames)
            {
                var labelArea = new Rectangle(
                    bounds.X + Theme.Px(3),
                    ratingTop,
                    bounds.Width - Theme.Px(6),
                    Theme.Px(15));

                TextRenderer.DrawText(graphics, item.FileName, Theme.SmallFont, labelArea,
                    selected ? Theme.Text : Theme.TextDim,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.Top |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

                ratingTop = labelArea.Bottom;
            }

            DrawRating(graphics, item, new Rectangle(bounds.X, ratingTop, bounds.Width, Theme.Px(13)));

            if (index == Selection.Focus && controlFocused)
            {
                using (GraphicsPath path = RoundedRectangle(bounds, Theme.CellCornerRadius))
                using (var pen = new Pen(Theme.Accent))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    graphics.DrawPath(pen, path);
                    graphics.SmoothingMode = SmoothingMode.None;
                }
            }
        }

        /// <summary>La casilla de papel —o de negro— sobre la que descansa la foto.</summary>
        private static void DrawCellSurface(Graphics graphics, Rectangle bounds,
                                            bool selected, bool hot, bool controlFocused)
        {
            Color fill;
            if (selected) fill = controlFocused ? Theme.CellSelected : Theme.CellSelectedInactive;
            else if (hot) fill = Theme.CellHover;
            else fill = Theme.CellBackground;

            graphics.SmoothingMode = SmoothingMode.AntiAlias;

            using (GraphicsPath path = RoundedRectangle(bounds, Theme.CellCornerRadius))
            using (var brush = new SolidBrush(fill))
                graphics.FillPath(brush, path);

            graphics.SmoothingMode = SmoothingMode.None;
        }

        /// <summary>
        /// La marca de selección: una barra al margen, como la que se traza a lápiz
        /// graso sobre una hoja de contactos. La foto lleva además el marco en rojo,
        /// que es lo que se ve de lejos; la barra es lo que se sigue con el dedo al
        /// repasar la columna.
        /// </summary>
        private static void DrawSelectionMark(Graphics graphics, Rectangle bounds,
                                              bool selected, bool controlFocused)
        {
            if (!selected) return;

            using (var brush = new SolidBrush(controlFocused ? Theme.Accent : Theme.AccentDim))
                graphics.FillRectangle(brush, bounds.X, bounds.Y + Theme.Px(2),
                                       Theme.Px(3), bounds.Height - Theme.Px(4));
        }

        private void DrawThumbnail(Graphics graphics, MediaItem item, Rectangle area, bool selected)
        {
            Bitmap thumbnail = item.Thumbnail;

            if (thumbnail == null) { DrawPlaceholder(graphics, item, area); return; }

            // Encaje conservando proporcion. La miniatura residente ya viene al
            // tamano de celda, asi que en el caso normal esto es una copia directa.
            double scale = Math.Min((double)area.Width / thumbnail.Width,
                                    (double)area.Height / thumbnail.Height);
            if (scale > 1) scale = 1;

            int width = Math.Max(1, (int)Math.Round(thumbnail.Width * scale));
            int height = Math.Max(1, (int)Math.Round(thumbnail.Height * scale));
            var destination = new Rectangle(
                area.X + (area.Width - width) / 2,
                area.Y + (area.Height - height) / 2,
                width, height);

            // Solo se filtra si hay que reescalar de verdad (cambio de zoom en curso).
            bool exact = width == thumbnail.Width && height == thumbnail.Height;
            graphics.InterpolationMode = exact ? InterpolationMode.NearestNeighbor : InterpolationMode.HighQualityBilinear;

            graphics.DrawImage(thumbnail, destination);

            // El marco del negativo. Al seleccionar engorda y se pone rojo: es el trazo
            // de lápiz graso que se da sobre la hoja, y se ve desde el otro lado de la
            // mesa sin tener que leer nada.
            float thickness = selected ? Math.Max(Theme.ImageBorder, Theme.Px(2)) : Theme.ImageBorder;

            if (thickness > 0)
            {
                using (var pen = new Pen(selected ? Theme.Accent : Theme.ImageBorderColor, thickness))
                    graphics.DrawRectangle(pen, destination.X, destination.Y,
                                           destination.Width - 1, destination.Height - 1);
            }
        }

        private void DrawPlaceholder(Graphics graphics, MediaItem item, Rectangle area)
        {
            int side = Math.Min(area.Width, area.Height) / 2;
            var box = new Rectangle(
                area.X + (area.Width - side) / 2,
                area.Y + (area.Height - side) / 2,
                side, side);

            // Se mezcla contra la casilla, que es lo que hay debajo, y no contra el
            // lienzo: sobre papel eran casi el mismo color y el hueco no se veía, así
            // que una foto que no había podido leerse parecía una celda vacía.
            using (var pen = new Pen(Theme.Blend(Theme.CellBackground, Theme.Text, 0.30)))
                graphics.DrawRectangle(pen, box);

            string label = item.State == ThumbnailState.Failed ? "?" : item.Badge;
            TextRenderer.DrawText(graphics, label, Theme.SmallFont, box,
                Theme.TextFaint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        /// <summary>
        /// Estrellas y etiqueta bajo la miniatura, centradas.
        ///
        /// Las estrellas vacías no se dibujan: en una carpeta de cuatrocientas fotos
        /// sin calificar, cuatrocientas hileras de estrellas huecas serían ruido y
        /// nada más. Sólo aparece lo que el usuario ha marcado, que es lo que
        /// permite localizar de un vistazo lo ya clasificado.
        /// </summary>
        private void DrawRating(Graphics graphics, MediaItem item, Rectangle bounds)
        {
            if (!item.HasRatingOrLabel) return;

            int glyph = Math.Max(Theme.Px(8), Math.Min(Theme.Px(12), bounds.Height - Theme.Px(2)));
            int starsWidth = item.Rating > 0 ? glyph * item.Rating + Theme.Px(2) * (item.Rating - 1) : 0;
            int chipWidth = ColorLabels.IsValid(item.ColorLabel) ? Theme.Px(8) : 0;
            int spacing = starsWidth > 0 && chipWidth > 0 ? Theme.Px(6) : 0;

            int total = starsWidth + spacing + chipWidth;
            if (total <= 0) return;

            int x = bounds.X + (bounds.Width - total) / 2;
            int y = bounds.Y + (bounds.Height - glyph) / 2;

            if (starsWidth > 0)
            {
                Glyphs.DrawStars(graphics, new Point(x, y), glyph, item.Rating, onlyFilled: true);
                x += starsWidth + spacing;
            }

            if (chipWidth > 0)
                Glyphs.DrawLabelChip(graphics, new Rectangle(x, y + Theme.Px(1), chipWidth, glyph - Theme.Px(2)),
                                     item.ColorLabel);
        }

        private void DrawBadge(Graphics graphics, MediaItem item, Rectangle imageArea)
        {
            Size textSize = TextRenderer.MeasureText(item.Badge, Theme.BadgeFont);
            var badge = new Rectangle(
                imageArea.X + Theme.Px(2),
                imageArea.Y + Theme.Px(2),
                textSize.Width + Theme.Px(8),
                textSize.Height + Theme.Px(2));

            using (GraphicsPath path = RoundedRectangle(badge, Theme.Px(2)))
            using (var brush = new SolidBrush(Color.FromArgb(210, Theme.RawBadge)))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.FillPath(brush, path);
                graphics.SmoothingMode = SmoothingMode.None;
            }

            TextRenderer.DrawText(graphics, item.Badge, Theme.BadgeFont, badge, Theme.TextOnAccent,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        private void DrawMarquee(Graphics graphics)
        {
            if (_marquee.Width <= 0 || _marquee.Height <= 0) return;

            using (var fill = new SolidBrush(Color.FromArgb(48, Theme.Accent)))
                graphics.FillRectangle(fill, _marquee);
            using (var pen = new Pen(Theme.Accent))
                graphics.DrawRectangle(pen, _marquee);
        }

        private void DrawCentredMessage(Graphics graphics, string message)
        {
            TextRenderer.DrawText(graphics, message, Theme.UiFont, ClientRectangle, Theme.TextFaint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        private static GraphicsPath RoundedRectangle(Rectangle bounds, int radius)
        {
            var path = new GraphicsPath();
            if (radius <= 0) { path.AddRectangle(bounds); return path; }

            int diameter = radius * 2;
            path.AddArc(bounds.X, bounds.Y, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter - 1, bounds.Y, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter - 1, bounds.Bottom - diameter - 1, diameter, diameter, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - diameter - 1, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        // ================================================================ miniaturas

        private void ResetRequestWindow()
        {
            _lastRequestedFirst = -1;
            _lastRequestedLast = -1;
        }

        /// <summary>
        /// Pide las miniaturas visibles mas un margen de anticipacion.
        ///
        /// Se encolan <b>de fuera hacia dentro</b> a proposito: la cola del pool es
        /// LIFO, asi que lo ultimo en entrar es lo primero en salir, y de ese modo
        /// las celdas del centro de la pantalla —las que el usuario esta mirando—
        /// se atienden antes que las del margen.
        /// </summary>
        private void RequestVisibleThumbnails(int first, int last)
        {
            int prefetch = _columns * 2;
            int from = Math.Max(0, first - prefetch);
            int to = Math.Min(_folder.Count - 1, last + prefetch);

            if (from == _lastRequestedFirst && to == _lastRequestedLast) return;
            _lastRequestedFirst = from;
            _lastRequestedLast = to;

            int centre = (first + last) / 2;
            var order = new List<int>(to - from + 1);
            for (int i = from; i <= to; i++) order.Add(i);
            order.Sort((a, b) => Math.Abs(b - centre).CompareTo(Math.Abs(a - centre)));

            foreach (int index in order)
                _thumbnails.Request(_folder.Items[index], _thumbnailSize);
        }

        // ================================================================ raton

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            CancelRename();
            Focus();
            DismissTip();

            int index = IndexAt(e.Location);
            bool control = (ModifierKeys & Keys.Control) != 0;
            bool shift = (ModifierKeys & Keys.Shift) != 0;

            if (index < 0)
            {
                if (e.Button == MouseButtons.Left)
                {
                    if (!control) Selection.Reset();
                    _marqueeActive = true;
                    _marqueeOrigin = new Point(e.X, e.Y + ScrollOffset);
                    _marquee = Rectangle.Empty;
                    Capture = true;
                }
                Invalidate();
                return;
            }

            if (e.Button == MouseButtons.Right && Selection.Contains(index))
                return;                                   // no deshacer la seleccion al abrir el menu

            if (shift && control) Selection.ExtendAdditive(index, _folder.Count);
            else if (shift) Selection.ExtendTo(index, _folder.Count);
            else if (control) Selection.Toggle(index);
            else Selection.SelectSingle(index);

            EnsureVisible(index);
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (_marqueeActive)
            {
                UpdateMarquee(e.Location);
                return;
            }

            int previousHot = _hotIndex;
            UpdateHotIndex(e.Location);

            // Al cambiar de celda el globo antiguo ya no vale; y en cualquier caso
            // la cuenta atrás vuelve a empezar con cada movimiento.
            if (previousHot != _hotIndex) DismissTip();
            RestartHover();
        }

        private void UpdateHotIndex(Point location)
        {
            int index = ClientRectangle.Contains(location) ? IndexAt(location) : -1;
            if (index == _hotIndex) return;

            _hotIndex = index;
            Invalidate();
        }

        private void UpdateMarquee(Point location)
        {
            var current = new Point(location.X, location.Y + ScrollOffset);

            var contentRectangle = Rectangle.FromLTRB(
                Math.Min(_marqueeOrigin.X, current.X), Math.Min(_marqueeOrigin.Y, current.Y),
                Math.Max(_marqueeOrigin.X, current.X), Math.Max(_marqueeOrigin.Y, current.Y));

            _marquee = new Rectangle(contentRectangle.X, contentRectangle.Y - ScrollOffset,
                                     contentRectangle.Width, contentRectangle.Height);

            // Solo se comprueban las filas que el marco toca: recorrer la carpeta
            // entera en cada movimiento del raton no escala a diez mil fotos.
            int rowHeight = _cellHeight + Theme.CellGap;
            int firstRow = Math.Max(0, (contentRectangle.Top - Theme.CellGap) / rowHeight);
            int lastRow = Math.Max(0, (contentRectangle.Bottom - Theme.CellGap) / rowHeight);

            var touched = new List<int>();
            int from = firstRow * _columns;
            int to = Math.Min(_folder.Count - 1, lastRow * _columns + _columns - 1);

            for (int index = from; index <= to; index++)
            {
                Rectangle bounds = CellBounds(index);
                bounds.Y += ScrollOffset;
                if (bounds.IntersectsWith(contentRectangle)) touched.Add(index);
            }

            Selection.Replace(touched, Selection.Anchor,
                              touched.Count > 0 ? touched[touched.Count - 1] : -1);
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_marqueeActive) return;

            _marqueeActive = false;
            _marquee = Rectangle.Empty;
            Capture = false;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            DismissTip();
            if (_hotIndex < 0) return;

            _hotIndex = -1;
            Invalidate();
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);
            if (e.Button != MouseButtons.Left) return;

            int index = IndexAt(e.Location);
            if (index >= 0) ItemActivated?.Invoke(this, _folder.Items[index]);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            CancelRename();
            DismissTip();

            if ((ModifierKeys & Keys.Control) != 0)
            {
                int step = Math.Sign(e.Delta) * Theme.Px(24);
                ThumbnailSizeChangeRequested?.Invoke(this, _thumbnailSize + step);
                return;
            }

            if (!_scrollBar.Visible) return;

            int lines = SystemInformation.MouseWheelScrollLines;
            if (lines <= 0) lines = 3;

            int delta = -(e.Delta / 120) * lines * _scrollBar.SmallChange;
            int maximum = Math.Max(0, _scrollBar.Maximum - _scrollBar.LargeChange + 1);
            _scrollBar.Value = Math.Max(0, Math.Min(maximum, _scrollBar.Value + delta));
        }

        // ================================================================ teclado

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
                case Keys.Home: case Keys.End: case Keys.PageUp: case Keys.PageDown:
                case Keys.Enter: case Keys.Space:
                    return true;
                default:
                    return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            DismissTip();
            if (_folder.Count == 0) return;

            bool shift = e.Shift;
            bool control = e.Control;
            int current = Selection.Focus >= 0 ? Selection.Focus : 0;
            int rowsPerPage = Math.Max(1, ViewportHeight / (_cellHeight + Theme.CellGap));
            int target = current;

            switch (e.KeyCode)
            {
                case Keys.Left: target = current - 1; break;
                case Keys.Right: target = current + 1; break;
                case Keys.Up: target = current - _columns; break;
                case Keys.Down: target = current + _columns; break;
                case Keys.Home: target = 0; break;
                case Keys.End: target = _folder.Count - 1; break;
                case Keys.PageUp: target = current - rowsPerPage * _columns; break;
                case Keys.PageDown: target = current + rowsPerPage * _columns; break;

                case Keys.A when control:
                    SelectAll();
                    Invalidate();
                    e.Handled = true;
                    return;

                case Keys.Enter:
                case Keys.Space:
                {
                    MediaItem item = FocusedItem;
                    if (item != null) ItemActivated?.Invoke(this, item);
                    e.Handled = true;
                    return;
                }

                default:
                    return;
            }

            target = Math.Max(0, Math.Min(_folder.Count - 1, target));
            if (shift) Selection.ExtendTo(target, _folder.Count);
            else if (control) Selection.MoveFocus(target);
            else Selection.SelectSingle(target);

            EnsureVisible(target);
            Invalidate();
            e.Handled = true;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        /// <summary>
        /// Olvida las miniaturas ya generadas para que se vuelvan a pedir. Se usa al
        /// activar o desactivar los ajustes de revelado, que cambian la imagen.
        /// </summary>
        public void ResetThumbnails()
        {
            foreach (MediaItem item in _folder.Items)
            {
                item.Thumbnail = null;
                item.State = ThumbnailState.None;
                item.ThumbnailSize = 0;
            }

            ResetRequestWindow();
            Invalidate();
        }

        // ================================================================ renombrar

        /// <summary>
        /// Se pide renombrar. El que escucha devuelve la ruta nueva si lo consigue.
        /// </summary>
        public event Func<MediaItem, string, string> RenameRequested;

        public bool IsRenaming => _renamingIndex >= 0;

        /// <summary>
        /// Abre el editor sobre la celda con el foco.
        ///
        /// Se edita en el sitio, y no en un diálogo, porque renombrar es una acción de
        /// ritmo: se recorre la carpeta y se van corrigiendo nombres. Un diálogo por
        /// archivo rompe ese ritmo.
        /// </summary>
        public void BeginRename()
        {
            int index = Selection.Focus;
            MediaItem item = _folder[index];
            if (item == null) return;

            EnsureVisible(index);
            UpdateLayout();

            Rectangle bounds = CellBounds(index);
            int top = bounds.Y + Theme.CellPadding + _thumbnailSize + Theme.Px(2);

            _renameBox.Bounds = new Rectangle(bounds.X + Theme.Px(2), top,
                                              bounds.Width - Theme.Px(4), Theme.Px(20));
            _renameBox.Text = item.FileName;
            _renamingIndex = index;

            _renameBox.Visible = true;
            _renameBox.BringToFront();
            _renameBox.Focus();

            // Se preselecciona el nombre sin la extensión: cambiarla es la excepción.
            int dot = item.FileName.LastIndexOf('.');
            _renameBox.Select(0, dot > 0 ? dot : item.FileName.Length);
        }

        private void OnRenameKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                e.SuppressKeyPress = true;
                CommitRename();
                Focus();
            }
            else if (e.KeyCode == Keys.Escape)
            {
                e.SuppressKeyPress = true;
                CancelRename();
                Focus();
            }
        }

        private void CommitRename()
        {
            if (_renamingIndex < 0) return;

            MediaItem item = _folder[_renamingIndex];
            string name = _renameBox.Text.Trim();
            _renamingIndex = -1;
            _renameBox.Visible = false;

            if (item == null || name.Length == 0 || name == item.FileName) return;

            string renamed = RenameRequested?.Invoke(item, name);
            if (!string.IsNullOrEmpty(renamed)) Invalidate();
        }

        public void CancelRename()
        {
            if (_renamingIndex < 0) return;

            _renamingIndex = -1;
            _renameBox.Visible = false;
        }

        /// <summary>
        /// Gira las miniaturas ya cargadas, sin volver a decodificar nada.
        ///
        /// Es lo que hace que girar se vea instantáneo: el archivo se reescribe en
        /// segundo plano, pero la rejilla responde en el mismo fotograma.
        /// </summary>
        public void RotateThumbnails(ICollection<MediaItem> items, bool clockwise)
        {
            if (items == null) return;

            RotateFlipType transform = clockwise
                ? RotateFlipType.Rotate90FlipNone
                : RotateFlipType.Rotate270FlipNone;

            foreach (MediaItem item in items) item.Thumbnail?.RotateFlip(transform);
            Invalidate();
        }

        /// <summary>Aplica las calificaciones leídas de los sidecars, ya en el hilo de interfaz.</summary>
        public void ApplyRatings(List<FolderModel.RatingEntry> entries)
        {
            if (entries == null || entries.Count == 0) return;

            foreach (FolderModel.RatingEntry entry in entries)
            {
                MediaItem item = _folder[entry.Index];
                if (item == null) continue;

                item.Rating = entry.Rating;
                item.ColorLabel = entry.Label;
                item.XmpLoaded = true;
            }
            Invalidate();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _repaintTimer?.Dispose();
                _hoverTimer?.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
