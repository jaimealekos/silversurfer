using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Formats;
using SilverSurfer.Imaging;
using SilverSurfer.Model;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Visor grande. Tiene dos modos, según cuántas fotos haya seleccionadas.
    ///
    /// <b>Una sola</b>: imagen a pantalla completa del panel, con zoom y paneo, y
    /// carga en dos tiempos —la vista previa embebida aparece en decenas de
    /// milisegundos y, si se queda corta para el tamaño del panel y Windows tiene el
    /// descodificador RAW, se revela el negativo en segundo plano y la imagen se
    /// sustituye sola—. Hace falta de verdad: un CR2 de Canon trae dentro un JPEG de
    /// 5616 px y no necesita el segundo paso, pero un ARW de Sony sólo trae 1616 px.
    ///
    /// <b>Varias</b>: mosaico. El espacio se reparte en una rejilla elegida para que
    /// cada foto salga lo mayor posible, y las imágenes se sirven de la caché de
    /// miniaturas siempre que quepan en ella, de modo que comparar doce tomas cuesta
    /// milisegundos en vez de doce decodificaciones.
    /// </summary>
    internal sealed class PreviewView : Control
    {
        private const float MinZoom = 0.02f;
        private const float MaxZoom = 16f;
        private const int MaxDecodeEdge = 4096;
        private const int HoverDelayMs = 500;

        /// <summary>Por debajo de esto una foto del mosaico ya no dice nada.</summary>
        private const int MinTileEdge = 76;
        private const int MaxTiles = 64;

        private readonly Settings _settings;
        private readonly ThumbnailStore _store;
        private readonly WorkQueue _queue = new WorkQueue("preview", 1);
        private readonly Timer _hoverTimer;

        private MediaItem[] _items = new MediaItem[0];

        // --- modo de una sola foto ---
        private Bitmap _bitmap;
        private int _loadedEdge;
        private bool _upgrading;
        private bool _whiteBalanceSkipped;
        private bool _fitToWindow = true;
        private float _zoom = 1f;
        private PointF _origin;
        private bool _panning;
        private Point _panStart;
        private PointF _panOrigin;

        // --- modo mosaico ---
        private Bitmap[] _tiles = new Bitmap[0];
        private int _hiddenCount;
        private int _columns = 1;
        private int _rows = 1;

        private bool _loading;

        public PreviewView(Settings settings, ThumbnailStore store)
        {
            _settings = settings;
            _store = store;

            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.UserPaint | ControlStyles.Selectable, true);
            BackColor = Theme.PreviewBackground;
            TabStop = false;

            _hoverTimer = new Timer { Interval = HoverDelayMs };
            _hoverTimer.Tick += (s, e) =>
            {
                _hoverTimer.Stop();
                if (_panning || !ClientRectangle.Contains(PointToClient(MousePosition))) return;

                MediaItem item = ItemAt(PointToClient(MousePosition));
                if (item != null) TipRequested?.Invoke(this, item);
            };
        }

        /// <summary>En modo pantalla completa se muestran más datos y responde a Escape.</summary>
        public bool FullScreen { get; set; }

        public event EventHandler CloseRequested;
        /// <summary>Petición de moverse al elemento anterior (-1) o siguiente (+1).</summary>
        public event EventHandler<int> NavigateRequested;
        /// <summary>Doble clic sobre una foto del mosaico: quedarse sólo con ella.</summary>
        public event EventHandler<MediaItem> ItemIsolated;
        public event EventHandler<MediaItem> TipRequested;
        public event EventHandler TipDismissed;

        private bool IsMosaic => _items.Length > 1;
        private MediaItem Single => _items.Length == 1 ? _items[0] : null;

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

        /// <summary>Muestra la selección: una foto grande, o un mosaico con todas.</summary>
        public void ShowItems(IList<MediaItem> items)
        {
            if (SameItems(items)) return;

            DismissTip();
            ReleaseImages();

            // Se filtran los nulos: un hueco en la lista acabaría en excepción a la
            // hora de cargar, y de nada sirve confiar en que quien llama los evite.
            var accepted = new List<MediaItem>(items?.Count ?? 0);
            if (items != null)
                foreach (MediaItem candidate in items)
                    if (candidate != null) accepted.Add(candidate);

            _items = accepted.ToArray();

            _upgrading = false;
            _hiddenCount = 0;
            _loadedEdge = 0;

            int generation = _queue.BumpGeneration();
            if (_items.Length == 0)
            {
                _loading = false;
                Invalidate();
                return;
            }

            _loading = true;
            Invalidate();
            StartLoad(generation);
        }

        public void ShowItem(MediaItem item)
            => ShowItems(item == null ? new MediaItem[0] : new[] { item });

        public void Clear() => ShowItems(new MediaItem[0]);

        private bool SameItems(IList<MediaItem> items)
        {
            int count = items?.Count ?? 0;
            if (count != _items.Length) return false;

            for (int i = 0; i < count; i++)
                if (!ReferenceEquals(items[i], _items[i])) return false;

            return true;
        }

        private void ReleaseImages()
        {
            _bitmap?.Dispose();
            _bitmap = null;

            foreach (Bitmap tile in _tiles) tile?.Dispose();
            _tiles = new Bitmap[0];

            _zoom = 1f;
            _origin = PointF.Empty;
        }

        // ================================================================ carga

        /// <summary>
        /// El tamaño objetivo se calcula en el hilo de interfaz: el trabajador no
        /// puede consultar las dimensiones del control.
        /// </summary>
        private void StartLoad(int generation)
        {
            if (IsMosaic)
            {
                LayoutMosaic();
                int visible = Math.Min(_items.Length, _columns * _rows);
                _hiddenCount = _items.Length - visible;
                _tiles = new Bitmap[visible];

                MediaItem[] items = _items;
                int tileEdge = TileEdge();
                _loadedEdge = tileEdge;
                _queue.Submit(null, generation, () => LoadMosaic(items, visible, tileEdge, generation));
                return;
            }

            MediaItem item = Single;
            int targetEdge = TargetEdge();
            _queue.Submit(item.FilePath, generation, () => LoadSingle(item, targetEdge, generation));
        }

        private int TargetEdge()
        {
            int longest = Math.Max(Width, Height);
            if (longest <= 0) longest = 1600;

            // Un poco por encima del panel para que un zoom moderado siga nítido,
            // pero con techo: decodificar 8000 px para un panel de 900 es tirar RAM.
            return Math.Min(MaxDecodeEdge, Math.Max(1024, (int)(longest * 1.6)));
        }

        private int TileEdge()
        {
            int tileWidth = Math.Max(1, Width / Math.Max(1, _columns));
            int tileHeight = Math.Max(1, Height / Math.Max(1, _rows));
            return (int)(Math.Max(tileWidth, tileHeight) * 1.25);
        }

        private void LoadSingle(MediaItem item, int targetEdge, int generation)
        {
            LoadOptions options = _settings.ColorManagePreview ? LoadOptions.ColorManaged : LoadOptions.None;
            DevelopSettings develop = _settings.ApplyDevelopSettings
                ? DevelopSettings.ForImage(item.FilePath)
                : null;

            // Primer tiempo: la vista previa embebida, en decenas de milisegundos.
            DecodedImage image = ImageLoader.Load(item.FilePath, item.Kind, targetEdge, options);
            if (image != null && develop != null)
                image.Bitmap = DevelopRenderer.Apply(image.Bitmap, develop);

            bool needsRawDevelop = NeedsRawDevelop(item, develop);
            _whiteBalanceSkipped = develop != null && develop.HasCustomWhiteBalance;

            if (generation != _queue.Generation) { image?.Dispose(); return; }
            Post(() => ApplySingle(item, image, targetEdge, generation, upgraded: false));

            // Segundo tiempo: revelar el negativo de verdad, ya sea para aplicarle el
            // balance de blancos del sidecar o porque la previa embebida se queda
            // corta para el tamaño del panel.
            bool wantsMoreResolution = image != null && image.CanUpgrade;
            if (!needsRawDevelop && !wantsMoreResolution) return;

            Post(() => { if (generation == _queue.Generation) { _upgrading = true; Invalidate(); } });

            DecodedImage better = needsRawDevelop
                ? DevelopFromRaw(item, develop, targetEdge)
                : ImageLoader.Load(item.FilePath, item.Kind, targetEdge, options | LoadOptions.AllowRawCodec);

            if (better != null && !needsRawDevelop && develop != null)
                better.Bitmap = DevelopRenderer.Apply(better.Bitmap, develop);

            if (generation != _queue.Generation) { better?.Dispose(); return; }
            Post(() => ApplySingle(item, better, targetEdge, generation, upgraded: true));
        }

        /// <summary>
        /// Merece la pena revelar el negativo cuando el sidecar trae exposición: es
        /// lo que sobre datos lineales significa exactamente lo que dice, y sobre una
        /// previa ya revelada sólo se puede aproximar.
        /// </summary>
        private bool NeedsRawDevelop(MediaItem item, DevelopSettings develop)
            => item.IsRaw && develop != null && Math.Abs(develop.Exposure) > 0.01
            && _settings.DevelopRawWithCodec && RawDeveloper.IsAvailable;

        /// <summary>
        /// Revela el negativo con el códec del sistema y le aplica encima lo que el
        /// códec no hace: curvas, recorte, contraste y demás.
        /// </summary>
        private DecodedImage DevelopFromRaw(MediaItem item, DevelopSettings develop, int targetEdge)
        {
            Bitmap bitmap = RawDeveloper.Develop(item.FilePath, develop, targetEdge);
            if (bitmap == null) return null;   // se queda lo que ya se está viendo

            Imaging.Orientation.ApplyUnlessAlreadyUpright(bitmap, ReadOrientation(item),
                                                          item.PixelWidth, item.PixelHeight);

            return new DecodedImage
            {
                Bitmap = DevelopRenderer.Apply(bitmap, develop, alreadyDeveloped: true),
                SourceWidth = bitmap.Width,
                SourceHeight = bitmap.Height
            };
        }

        private static int ReadOrientation(MediaItem item)
        {
            ExifData exif = item.Exif;
            return exif?.Orientation ?? Imaging.Orientation.Normal;
        }

        /// <summary>
        /// Las fotos del mosaico se cargan una a una y se van entregando según
        /// llegan: la rejilla se rellena a la vista en vez de aparecer de golpe al
        /// final, que con doce negativos serían varios segundos en blanco.
        /// </summary>
        private void LoadMosaic(MediaItem[] items, int visible, int tileEdge, int generation)
        {
            for (int i = 0; i < visible; i++)
            {
                if (generation != _queue.Generation) return;

                Bitmap bitmap = LoadTile(items[i], tileEdge);
                int index = i;
                Post(() => ApplyTile(index, bitmap, generation));
            }

            Post(() => { if (generation == _queue.Generation) { _loading = false; Invalidate(); } });
        }

        private Bitmap LoadTile(MediaItem item, int tileEdge)
        {
            try
            {
                // Mientras la celda no supere el tamaño de la caché de miniaturas, se
                // sirve de ahí: es la diferencia entre milisegundos y decodificar.
                if (_store != null && tileEdge <= ThumbnailStore.MaxEdge)
                {
                    Bitmap cached = _store.LoadOrCreate(
                        item.FilePath, item.Kind, item.FileLength, item.ModifiedUtc,
                        _settings.ApplyDevelopSettings);
                    if (cached != null) return cached;
                }

                DecodedImage image = ImageLoader.Load(item.FilePath, item.Kind, tileEdge, LoadOptions.None);
                return Develop(item, image?.Bitmap);
            }
            catch (Exception ex)
            {
                Log.Error("PreviewView.LoadTile", ex);
                return null;
            }
        }

        /// <summary>Aplica los ajustes de revelado del sidecar, si están activados.</summary>
        private Bitmap Develop(MediaItem item, Bitmap bitmap)
        {
            if (bitmap == null || !_settings.ApplyDevelopSettings) return bitmap;

            DevelopSettings develop = DevelopSettings.ForImage(item.FilePath);
            if (develop == null) return bitmap;

            // Se anota para poder avisarlo en el rótulo: el balance de blancos de
            // Camera Raw no se puede reproducir sobre una imagen ya revelada, y sin
            // ese aviso el dominante de color parecería un fallo del programa.
            _whiteBalanceSkipped = develop.HasCustomWhiteBalance;

            return DevelopRenderer.Apply(bitmap, develop);
        }

        private void Post(Action action)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke(action); }
            catch (Exception) { /* la ventana se está cerrando */ }
        }

        private void ApplySingle(MediaItem item, DecodedImage image, int targetEdge,
                                 int generation, bool upgraded)
        {
            if (generation != _queue.Generation || !ReferenceEquals(item, Single))
            {
                image?.Dispose();
                return;
            }

            if (upgraded) _upgrading = false;

            if (image?.Bitmap == null)
            {
                if (!upgraded) { _loading = false; Invalidate(); }
                return;
            }

            // Las dimensiones reales sirven al panel de metadatos.
            if (item.PixelWidth <= 0 && !image.FromEmbeddedPreview)
            {
                item.PixelWidth = image.SourceWidth;
                item.PixelHeight = image.SourceHeight;
            }

            _bitmap?.Dispose();
            _bitmap = image.Bitmap;
            _loadedEdge = targetEdge;
            _loading = false;

            if (_fitToWindow) FitToWindow();
            Invalidate();
        }

        private void ApplyTile(int index, Bitmap bitmap, int generation)
        {
            if (generation != _queue.Generation || index >= _tiles.Length)
            {
                bitmap?.Dispose();
                return;
            }

            _tiles[index]?.Dispose();
            _tiles[index] = bitmap;
            Invalidate(TileBounds(index));
        }

        // ================================================================ mosaico

        /// <summary>
        /// Elige el reparto en filas y columnas que deja cada foto lo mayor posible.
        ///
        /// Se prueban todas las combinaciones y se puntúa suponiendo fotos de 3:2, que
        /// es lo que sale de una cámara. Repartir «a ojo» —raíz cuadrada del número—
        /// desperdicia la mitad del panel cuando éste es alto y estrecho.
        /// </summary>
        private void LayoutMosaic()
        {
            int count = Math.Min(_items.Length, MaxTilesFor());
            int width = Math.Max(1, Width);
            int height = Math.Max(1, Height);

            _columns = 1;
            _rows = count;
            double best = -1;

            for (int columns = 1; columns <= count; columns++)
            {
                int rows = (count + columns - 1) / columns;
                double fitted = Math.Min((double)width / columns / 3.0, (double)height / rows / 2.0);
                if (fitted <= best) continue;

                best = fitted;
                _columns = columns;
                _rows = rows;
            }
        }

        /// <summary>Cuántas caben sin que ninguna baje del mínimo legible.</summary>
        private int MaxTilesFor()
        {
            int minimum = Theme.Px(MinTileEdge);
            int columns = Math.Max(1, Width / (minimum * 3 / 2));
            int rows = Math.Max(1, Height / minimum);
            return Math.Max(1, Math.Min(MaxTiles, columns * rows));
        }

        private Rectangle TileBounds(int index)
        {
            if (_columns <= 0 || _rows <= 0) return Rectangle.Empty;

            int column = index % _columns;
            int row = index / _columns;

            int left = Width * column / _columns;
            int right = Width * (column + 1) / _columns;
            int top = Height * row / _rows;
            int bottom = Height * (row + 1) / _rows;

            return Rectangle.FromLTRB(left, top, right, bottom);
        }

        /// <summary>Qué foto hay bajo un punto. En modo de una sola, siempre esa.</summary>
        private MediaItem ItemAt(Point location)
        {
            if (!IsMosaic) return Single;

            for (int i = 0; i < _tiles.Length; i++)
                if (TileBounds(i).Contains(location)) return _items[i];

            return null;
        }

        // ================================================================ zoom

        public void FitToWindow()
        {
            _fitToWindow = true;
            if (_bitmap == null) return;

            float scale = Math.Min((float)Width / _bitmap.Width, (float)Height / _bitmap.Height);
            _zoom = Math.Min(1f, scale);           // no se amplía al ajustar
            CentreImage();
            Invalidate();
        }

        public void ZoomToActualSize()
        {
            if (_bitmap == null) return;

            _fitToWindow = false;
            _zoom = 1f;
            CentreImage();
            Invalidate();
        }

        private void CentreImage()
        {
            if (_bitmap == null) return;

            _origin = new PointF(
                (Width - _bitmap.Width * _zoom) / 2f,
                (Height - _bitmap.Height * _zoom) / 2f);
        }

        private void ZoomAt(Point anchor, float factor)
        {
            if (_bitmap == null) return;

            float target = Math.Max(MinZoom, Math.Min(MaxZoom, _zoom * factor));
            if (Math.Abs(target - _zoom) < 0.0001f) return;

            // Se conserva el punto de la imagen que hay bajo el cursor.
            float imageX = (anchor.X - _origin.X) / _zoom;
            float imageY = (anchor.Y - _origin.Y) / _zoom;

            _zoom = target;
            _fitToWindow = false;
            _origin = new PointF(anchor.X - imageX * _zoom, anchor.Y - imageY * _zoom);

            ClampOrigin();
            Invalidate();
        }

        /// <summary>Si la imagen cabe, se centra; si no, se impide arrastrarla fuera de la vista.</summary>
        private void ClampOrigin()
        {
            if (_bitmap == null) return;

            float width = _bitmap.Width * _zoom;
            float height = _bitmap.Height * _zoom;

            _origin.X = width <= Width
                ? (Width - width) / 2f
                : Math.Max(Width - width, Math.Min(0, _origin.X));

            _origin.Y = height <= Height
                ? (Height - height) / 2f
                : Math.Max(Height - height, Math.Min(0, _origin.Y));
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);

            if (IsMosaic)
            {
                // Recolocar es gratis: las imágenes ya cargadas se reescalan al
                // pintar. Sólo se vuelve a decodificar si cambia cuántas caben o si
                // las celdas han crecido lo bastante como para que se noten blandas.
                // Sin esto, arrastrar el divisor recargaría el mosaico entero en cada
                // píxel de movimiento.
                int loadedTiles = _tiles.Length;
                LayoutMosaic();
                int visible = Math.Min(_items.Length, _columns * _rows);

                if (visible != loadedTiles || TileEdge() > _loadedEdge * 1.25)
                {
                    int generation = _queue.BumpGeneration();
                    ReleaseImages();
                    StartLoad(generation);
                }

                Invalidate();
                return;
            }

            if (_fitToWindow) FitToWindow();
            else ClampOrigin();

            // Al pasar a pantalla completa el panel crece mucho; lo cargado para el
            // panel pequeño se vería blando, así que se vuelve a decodificar. Sin
            // soltar la imagen actual: se sigue viendo hasta que llegue la nueva.
            if (_bitmap != null && _loadedEdge > 0 && Math.Max(Width, Height) > _loadedEdge * 1.25)
            {
                MediaItem item = Single;
                if (item != null)
                {
                    int generation = _queue.BumpGeneration();
                    int targetEdge = TargetEdge();
                    _loadedEdge = targetEdge;      // evita reentrar mientras se carga
                    _queue.Submit(item.FilePath, generation, () => LoadSingle(item, targetEdge, generation));
                }
            }

            Invalidate();
        }

        /// <summary>
        /// Gira lo que se está mostrando, sin recargar. Sólo las fotos indicadas: en
        /// una selección mixta puede haber formatos que no admiten giro.
        /// </summary>
        public void RotateDisplayed(ICollection<MediaItem> items, bool clockwise)
        {
            if (items == null || items.Count == 0) return;

            RotateFlipType transform = clockwise
                ? RotateFlipType.Rotate90FlipNone
                : RotateFlipType.Rotate270FlipNone;

            if (!IsMosaic)
            {
                MediaItem single = Single;
                if (single != null && items.Contains(single) && _bitmap != null)
                {
                    _bitmap.RotateFlip(transform);
                    if (_fitToWindow) FitToWindow();
                    else ClampOrigin();
                }
            }
            else
            {
                for (int i = 0; i < _tiles.Length; i++)
                    if (_tiles[i] != null && items.Contains(_items[i]))
                        _tiles[i].RotateFlip(transform);
            }

            Invalidate();
        }

        /// <summary>Vuelve a cargar lo que haya, en el modo que toque.</summary>
        public void Reload()
        {
            if (_items.Length == 0) return;

            int generation = _queue.BumpGeneration();
            ReleaseImages();
            _loading = true;
            StartLoad(generation);
            Invalidate();
        }

        // ================================================================ pintado

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            using (var background = new SolidBrush(Theme.PreviewBackground))
                graphics.FillRectangle(background, ClientRectangle);

            if (_items.Length == 0)
            {
                DrawMessage(graphics, "Sin selección");
                return;
            }

            if (IsMosaic) PaintMosaic(graphics);
            else PaintSingle(graphics);

            DrawOverlay(graphics);
        }

        private void PaintSingle(Graphics graphics)
        {
            if (_bitmap == null)
            {
                DrawMessage(graphics, _loading ? "Cargando…" : "No se puede mostrar esta imagen");
                return;
            }

            var destination = new RectangleF(_origin.X, _origin.Y,
                                             _bitmap.Width * _zoom, _bitmap.Height * _zoom);

            // Reducir pide filtrado bueno; ampliar mucho pide ver el píxel tal cual,
            // que es lo que quiere quien comprueba el enfoque.
            graphics.InterpolationMode = _zoom >= 2.5f ? InterpolationMode.NearestNeighbor
                                       : _zoom < 1f ? InterpolationMode.HighQualityBicubic
                                       : InterpolationMode.HighQualityBilinear;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.CompositingQuality = CompositingQuality.HighQuality;

            graphics.DrawImage(_bitmap, destination);
        }

        private void PaintMosaic(Graphics graphics)
        {
            graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;

            int gap = Theme.Px(4);

            for (int i = 0; i < _tiles.Length; i++)
            {
                Rectangle cell = TileBounds(i);
                cell.Inflate(-gap, -gap);
                if (cell.Width <= 0 || cell.Height <= 0) continue;

                Bitmap tile = _tiles[i];
                if (tile == null)
                {
                    using (var pen = new Pen(Theme.Blend(Theme.PreviewBackground, Theme.Text, 0.12)))
                        graphics.DrawRectangle(pen, cell);
                    continue;
                }

                double scale = Math.Min((double)cell.Width / tile.Width, (double)cell.Height / tile.Height);
                int width = Math.Max(1, (int)Math.Round(tile.Width * scale));
                int height = Math.Max(1, (int)Math.Round(tile.Height * scale));

                var destination = new Rectangle(
                    cell.X + (cell.Width - width) / 2,
                    cell.Y + (cell.Height - height) / 2,
                    width, height);

                graphics.DrawImage(tile, destination);

                if (ColorLabels.IsValid(_items[i].ColorLabel) || _items[i].Rating > 0)
                    DrawTileMarks(graphics, _items[i], destination);
            }
        }

        /// <summary>Estrellas y etiqueta sobre la esquina de cada foto del mosaico.</summary>
        private void DrawTileMarks(Graphics graphics, MediaItem item, Rectangle bounds)
        {
            int glyph = Math.Max(Theme.Px(7), Math.Min(Theme.Px(11), bounds.Height / 12));
            int x = bounds.X + Theme.Px(4);
            int y = bounds.Bottom - glyph - Theme.Px(4);

            if (item.Rating > 0)
            {
                Glyphs.DrawStars(graphics, new Point(x, y), glyph, item.Rating, onlyFilled: true);
                x += glyph * item.Rating + Theme.Px(2) * (item.Rating - 1) + Theme.Px(5);
            }

            if (ColorLabels.IsValid(item.ColorLabel))
                Glyphs.DrawLabelChip(graphics, new Rectangle(x, y, Theme.Px(7), glyph), item.ColorLabel);
        }

        private void DrawMessage(Graphics graphics, string message)
        {
            TextRenderer.DrawText(graphics, message, Theme.UiFont, ClientRectangle, Theme.TextFaint,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }

        private void DrawOverlay(Graphics graphics)
        {
            string caption = BuildCaption();
            if (string.IsNullOrEmpty(caption)) return;

            Size textSize = TextRenderer.MeasureText(caption, Theme.SmallFont);
            var pill = new Rectangle(
                Theme.Px(10),
                Height - textSize.Height - Theme.Px(20),
                Math.Min(textSize.Width + Theme.Px(16), Width - Theme.Px(20)),
                textSize.Height + Theme.Px(8));

            using (var brush = new SolidBrush(Color.FromArgb(170, 0, 0, 0)))
                graphics.FillRectangle(brush, pill);

            TextRenderer.DrawText(graphics, caption, Theme.SmallFont, pill, Theme.Text,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private string BuildCaption()
        {
            if (IsMosaic)
            {
                string caption = _hiddenCount > 0
                    ? $"{_tiles.Length} de {_items.Length} seleccionadas"
                    : $"{_items.Length} seleccionadas";

                if (_hiddenCount > 0) caption += $"   ·   {_hiddenCount} no caben";
                return caption;
            }

            MediaItem item = Single;
            if (item == null) return null;

            string text = item.FileName;
            text += _upgrading ? "   ·   mejorando…" : $"   ·   {Math.Round(_zoom * 100)} %";

            if (_whiteBalanceSkipped && _settings.ApplyDevelopSettings)
                text += "   ·   balance de blancos del .xmp no aplicado";

            if (FullScreen && item.Exif != null)
            {
                string summary = item.Exif.SummaryText;
                if (!string.IsNullOrEmpty(summary)) text += "   ·   " + summary;
            }
            return text;
        }

        // ================================================================ ratón

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            DismissTip();
            if (FullScreen) Focus();

            // En mosaico no hay zoom ni paneo: no hay una imagen que mover.
            if (IsMosaic || e.Button != MouseButtons.Left || _bitmap == null) return;

            _panning = true;
            _panStart = e.Location;
            _panOrigin = _origin;
            Capture = true;
            Cursor = Cursors.SizeAll;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);

            if (!_panning)
            {
                RestartHover();
                return;
            }

            DismissTip();
            _origin = new PointF(_panOrigin.X + (e.X - _panStart.X), _panOrigin.Y + (e.Y - _panStart.Y));
            _fitToWindow = false;
            ClampOrigin();
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (!_panning) return;

            _panning = false;
            Capture = false;
            Cursor = Cursors.Default;
        }

        protected override void OnMouseDoubleClick(MouseEventArgs e)
        {
            base.OnMouseDoubleClick(e);

            if (IsMosaic)
            {
                // Doble clic sobre una del mosaico: quedarse sólo con ella.
                MediaItem item = ItemAt(e.Location);
                if (item != null) ItemIsolated?.Invoke(this, item);
                return;
            }

            if (_bitmap == null) return;
            if (_fitToWindow) ZoomToActualSize();
            else FitToWindow();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            DismissTip();
            if (IsMosaic || _bitmap == null) return;

            ZoomAt(e.Location, e.Delta > 0 ? 1.2f : 1f / 1.2f);
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            DismissTip();
        }

        // ================================================================ teclado

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left: case Keys.Right: case Keys.Escape:
                    return FullScreen || base.IsInputKey(keyData);
                default:
                    return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);

            switch (e.KeyCode)
            {
                case Keys.Escape:
                    if (FullScreen) { CloseRequested?.Invoke(this, EventArgs.Empty); e.Handled = true; }
                    break;

                case Keys.D0: case Keys.NumPad0: case Keys.F:
                    FitToWindow();
                    e.Handled = true;
                    break;

                case Keys.D1: case Keys.NumPad1:
                    ZoomToActualSize();
                    e.Handled = true;
                    break;

                case Keys.Add: case Keys.Oemplus:
                    ZoomAt(new Point(Width / 2, Height / 2), 1.25f);
                    e.Handled = true;
                    break;

                case Keys.Subtract: case Keys.OemMinus:
                    ZoomAt(new Point(Width / 2, Height / 2), 1f / 1.25f);
                    e.Handled = true;
                    break;

                case Keys.Left:
                    if (FullScreen) { NavigateRequested?.Invoke(this, -1); e.Handled = true; }
                    break;

                case Keys.Right:
                    if (FullScreen) { NavigateRequested?.Invoke(this, 1); e.Handled = true; }
                    break;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _hoverTimer?.Dispose();
                _queue.Dispose();
                ReleaseImages();
            }
            base.Dispose(disposing);
        }
    }
}
