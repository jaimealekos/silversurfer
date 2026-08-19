using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Imaging;
using SilverSurfer.Model;

// System.Threading aporta Interlocked y ThreadPool, pero trae consigo otro Timer.
using Timer = System.Windows.Forms.Timer;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Ventana principal: compone los paneles, encamina las ordenes y es el unico
    /// sitio donde las piezas se conocen entre si.
    ///
    /// La disposicion se calcula a mano en <see cref="ArrangeChildren"/> en vez de
    /// usar <c>SplitContainer</c> o <c>TableLayoutPanel</c>. Son treinta lineas de
    /// aritmetica, pero a cambio no hay paneles anidados, no hay repintados en
    /// cascada al arrastrar un divisor, y el modo pantalla completa se reduce a
    /// darle otras coordenadas al mismo visor.
    /// </summary>
    internal sealed class MainForm : Form
    {
        private readonly Settings _settings;
        private readonly ThumbnailStore _store;
        private readonly ThumbnailProvider _thumbnails;

        private readonly FolderTreeView _tree;
        private readonly ThumbnailGridView _grid;
        private readonly PreviewView _preview;
        private readonly MetadataView _metadata;
        private readonly StatusBarView _status;

        private readonly MetadataTip _tip = new MetadataTip();
        private readonly PanelHeader _metadataHeader = new PanelHeader("Metadatos");

        private readonly SplitterBar _treeSplitter = new SplitterBar(vertical: true);
        private readonly SplitterBar _sideSplitter = new SplitterBar(vertical: true);
        private readonly SplitterBar _metadataSplitter = new SplitterBar(vertical: false);

        /// <summary>
        /// Escrituras de XMP: un solo hilo, y en orden de llegada. Si fuese LIFO
        /// como la de miniaturas, calificar deprisa —Ctrl+3 y acto seguido Ctrl+4—
        /// dejaría escrito en el sidecar el valor antiguo.
        /// </summary>
        private readonly WorkQueue _ratingWriter = new WorkQueue("rating", 1, lastInFirstOut: false);

        private readonly ToolStrip _toolbar = new ToolStrip();
        private readonly ToolStripTextBox _pathBox = new ToolStripTextBox();
        private readonly ToolStripDropDownButton _sendToButton = new ToolStripDropDownButton("Enviar a");
        private readonly ToolStripDropDownButton _sortButton = new ToolStripDropDownButton("Orden");
        private readonly ToolStripDropDownButton _viewButton = new ToolStripDropDownButton("Vista");
        private readonly ToolStripButton _refreshButton = new ToolStripButton();
        private readonly ToolStripButton _themeButton = new ToolStripButton();
        private readonly ToolStripButton _developButton = new ToolStripButton();
        private readonly ZoomSlider _zoomSlider = new ZoomSlider();
        private readonly ToolStripControlHost _zoomHost;

        private readonly Timer _previewDebounce = new Timer { Interval = 130 };
        private readonly List<string> _history = new List<string>();

        /// <summary>Ancho con el que se pintó la vista previa; base para arrastrar el divisor.</summary>
        private int _sidePanelWidth;

        /// <summary>Rutas que hay que dejar seleccionadas cuando termine el listado en curso.</summary>
        private List<string> _selectAfterScan;

        /// <summary>
        /// Aviso que hay que dejar en la barra de estado cuando termine ese listado.
        /// Anunciar lo que se acaba de pegar antes de releer la carpeta no serviría de
        /// nada: el recuento de elementos lo borraría medio segundo después.
        /// </summary>
        private string _statusAfterScan;

        private int _historyIndex = -1;
        private int _scanToken;
        private bool _fullPreview;
        private string _currentFolder = string.Empty;

        public MainForm(Settings settings, string startFolder)
        {
            _settings = settings;

            Theme.SetDpi(DeviceDpi);

            _store = new ThumbnailStore(AppPaths.ThumbnailCacheDirectory, Theme.CellBackground);
            _thumbnails = new ThumbnailProvider(_store, settings.MemoryBudgetMB);

            _tree = new FolderTreeView();
            _grid = new ThumbnailGridView(_thumbnails);
            _preview = new PreviewView(settings, _store);
            _metadata = new MetadataView();
            _status = new StatusBarView();
            _zoomHost = new ToolStripControlHost(_zoomSlider);

            BuildWindow();
            BuildToolbar();
            BuildContextMenu();
            WireEvents();

            ApplySettingsToControls();

            // Si lo que llega es un archivo, se abre su carpeta y se deja seleccionado.
            if (!string.IsNullOrEmpty(startFolder) && File.Exists(startFolder))
            {
                StartFile = startFolder;
                StartFolder = Path.GetDirectoryName(startFolder);
            }
            else
            {
                StartFolder = startFolder;
            }
        }

        private string StartFolder { get; set; }

        /// <summary>Foto que hay que dejar seleccionada al abrir la carpeta, si la hay.</summary>
        private string StartFile { get; set; }

        // ================================================================ construccion

        private void BuildWindow()
        {
            Text = "SilverSurfer";
            BackColor = Theme.WindowBackground;
            ForeColor = Theme.Text;
            Font = Theme.UiFont;
            MinimumSize = new Size(Theme.Px(820), Theme.Px(520));
            StartPosition = FormStartPosition.Manual;
            AllowDrop = true;
            KeyPreview = true;
            DoubleBuffered = true;
            Icon = AppIcon.Create();

            _metadataHeader.Expanded = _settings.ShowMetadataPanel;

            Controls.Add(_tree);
            Controls.Add(_metadataSplitter);
            Controls.Add(_metadataHeader);
            Controls.Add(_metadata);
            Controls.Add(_treeSplitter);
            Controls.Add(_grid);
            Controls.Add(_sideSplitter);
            Controls.Add(_preview);
            Controls.Add(_status);
            Controls.Add(_toolbar);
        }

        private void BuildToolbar()
        {
            _toolbar.Renderer = new DarkRenderer();
            _toolbar.BackColor = Theme.ToolbarBackground;
            _toolbar.ForeColor = Theme.Text;
            _toolbar.GripStyle = ToolStripGripStyle.Hidden;
            _toolbar.Padding = new Padding(Theme.Px(6), 0, Theme.Px(6), 0);
            _toolbar.ImageScalingSize = new Size(Theme.Px(16), Theme.Px(16));
            _toolbar.Font = Theme.UiFont;

            // Atrás y Subir viven sólo en el teclado (Alt+← y Retroceso): ocupaban
            // sitio en la barra para algo que se usa sin mirar.
            //
            // El orden es por frecuencia de uso creciente hacia dentro: el modo
            // claro/oscuro se toca una vez al día, XMP varias veces por carpeta, y
            // recargar es lo más raro de todo —F5 lo cubre— así que queda pegado al
            // separador y lejos del borde, donde no se pulsa por descuido.
            _themeButton.DisplayStyle = ToolStripItemDisplayStyle.Image;
            _themeButton.ImageScaling = ToolStripItemImageScaling.None;
            _themeButton.AutoToolTip = false;
            _themeButton.Click += (s, e) => ToggleAppearance();
            UpdateThemeIcon();
            _toolbar.Items.Add(_themeButton);

            _developButton.DisplayStyle = ToolStripItemDisplayStyle.Text;
            _developButton.Text = "XMP";
            _developButton.CheckOnClick = true;
            _developButton.Checked = _settings.ApplyDevelopSettings;
            _developButton.ToolTipText =
                "Mostrar los ajustes de revelado guardados en el .xmp por Camera Raw";
            _developButton.AutoToolTip = false;
            _developButton.CheckedChanged += (s, e) => ToggleDevelop(_developButton.Checked);
            _toolbar.Items.Add(_developButton);

            _refreshButton.DisplayStyle = ToolStripItemDisplayStyle.Image;
            _refreshButton.ImageScaling = ToolStripItemImageScaling.None;
            _refreshButton.ToolTipText = "Volver a leer la carpeta (F5)";
            _refreshButton.AutoToolTip = false;
            _refreshButton.Click += (s, e) => OnRefresh();
            UpdateRefreshIcon();
            _toolbar.Items.Add(_refreshButton);

            _toolbar.Items.Add(new ToolStripSeparator());

            _pathBox.BackColor = Theme.InputBackground;
            _pathBox.ForeColor = Theme.Text;
            _pathBox.BorderStyle = BorderStyle.FixedSingle;
            _pathBox.Font = Theme.UiFont;
            // Sin esto el ToolStrip decide el ancho por el contenido e ignora el
            // reparto que hace LayoutToolbar.
            _pathBox.AutoSize = false;
            _pathBox.Width = Theme.Px(320);
            _pathBox.KeyDown += OnPathBoxKeyDown;
            _toolbar.Items.Add(_pathBox);

            _toolbar.Items.Add(new ToolStripSeparator());

            _sortButton.DropDownOpening += (s, e) => BuildSortMenu();
            _sortButton.ShowDropDownArrow = true;
            _toolbar.Items.Add(_sortButton);

            _viewButton.DropDownOpening += (s, e) => BuildViewMenu();
            _viewButton.ShowDropDownArrow = true;
            _toolbar.Items.Add(_viewButton);

            _toolbar.Items.Add(new ToolStripSeparator());

            _zoomSlider.Minimum = Settings.MinThumbnailSize;
            _zoomSlider.Maximum = Settings.MaxThumbnailSize;
            _zoomSlider.Size = new Size(Theme.Px(110), Theme.Px(22));
            _zoomHost.AutoSize = false;
            _zoomHost.Size = _zoomSlider.Size;
            _zoomHost.Margin = new Padding(Theme.Px(4), Theme.Px(6), Theme.Px(4), Theme.Px(6));
            _zoomHost.BackColor = Theme.ToolbarBackground;
            _toolbar.Items.Add(_zoomHost);

            _toolbar.Items.Add(new ToolStripSeparator());

            _sendToButton.DropDownOpening += (s, e) => BuildSendToMenu(_sendToButton.DropDown.Items);
            _sendToButton.ShowDropDownArrow = true;
            _toolbar.Items.Add(_sendToButton);

            _toolbar.Items.Add(MakeButton("Ajustes", "Configurar aplicaciones externas y caché", OnSettings));
        }

        private static ToolStripButton MakeButton(string text, string tooltip, Action action)
        {
            var button = new ToolStripButton(text)
            {
                DisplayStyle = ToolStripItemDisplayStyle.Text,
                ToolTipText = tooltip,
                AutoToolTip = false
            };
            button.Click += (s, e) => action();
            return button;
        }

        /// <summary>Redibuja el icono de recargar a la densidad actual de pantalla.</summary>
        private void UpdateRefreshIcon()
        {
            Image previous = _refreshButton.Image;
            _refreshButton.Image = Glyphs.RefreshIcon(Theme.Px(16), Theme.Text);
            previous?.Dispose();
        }

        /// <summary>
        /// Redibuja el icono de claro/oscuro y ajusta lo que dice al pasar el ratón.
        /// El rótulo nombra <b>a dónde se va</b>, no dónde se está: es lo que quiere
        /// saber quien tiene el puntero encima del botón.
        /// </summary>
        private void UpdateThemeIcon()
        {
            Image previous = _themeButton.Image;
            _themeButton.Image = Glyphs.AppearanceIcon(Theme.Px(16), Theme.Text, Theme.Preset.IsDark);
            previous?.Dispose();

            _themeButton.ToolTipText = Theme.Preset.IsDark
                ? "Cambiar al modo claro"
                : "Cambiar al modo oscuro";
        }

        private void BuildContextMenu()
        {
            var menu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = true };
            menu.Opening += (s, e) =>
            {
                // Sin carpeta abierta no hay nada que ofrecer. Con carpeta y sin nada
                // seleccionado sí lo hay, y es lo más necesario de todo: pegar. Antes
                // el menú se cancelaba, y en una carpeta vacía —que es justo donde se
                // pega— no había forma de llegar a la orden.
                if (string.IsNullOrEmpty(_currentFolder)) { e.Cancel = true; return; }

                bool anySelected = _grid.SelectedItems().Count > 0;
                menu.Items.Clear();

                if (anySelected)
                {
                    BuildSendToMenu(menu.Items);
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add(BuildRatingMenu());
                    menu.Items.Add(BuildLabelMenu());
                    menu.Items.Add(new ToolStripSeparator());
                }

                menu.Items.Add(Command("Copiar", "Ctrl+C", () => CopyToClipboard(cut: false), anySelected));
                menu.Items.Add(Command("Cortar", "Ctrl+X", () => CopyToClipboard(cut: true), anySelected));
                menu.Items.Add(Command("Pegar", "Ctrl+V", () => PasteInto(_currentFolder), FileClipboard.HasFiles));

                if (anySelected)
                {
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add(Command("Cambiar nombre", "F2", () => _grid.BeginRename()));
                    menu.Items.Add(new ToolStripSeparator());
                    menu.Items.Add("Abrir con la aplicación predeterminada", null, (a, b) => OnOpenWithDefault());
                    menu.Items.Add("Mostrar en el Explorador", null, (a, b) => OnRevealInExplorer());
                    menu.Items.Add("Copiar ruta", null, (a, b) => OnCopyPath());
                }

                menu.Items.Add(new ToolStripSeparator());
                menu.Items.Add(Command("Seleccionar todo", "Ctrl+A",
                                       () => { _grid.SelectAll(); _grid.Invalidate(); },
                                       _grid.Folder.Count > 0));
            };
            _grid.ContextMenuStrip = menu;

            var folderMenu = new ContextMenuStrip { Renderer = new DarkRenderer(), ShowImageMargin = false };
            folderMenu.Opening += (s, e) =>
            {
                folderMenu.Items.Clear();

                // El menú actúa sobre la carpeta que hay bajo el puntero, no sobre la
                // que estuviera seleccionada: es lo que espera cualquiera.
                TreeNode node = _tree.GetNodeAt(_tree.PointToClient(MousePosition));
                if (node == null) { e.Cancel = true; return; }
                _tree.SelectedNode = node;

                string folder = node.Tag as string;

                folderMenu.Items.Add(Command("Cambiar nombre", "F2", () => _tree.BeginRenameFolder()));
                folderMenu.Items.Add("Mostrar en el Explorador", null,
                    (a, b) => EditorLauncher.RevealInExplorer(folder));
                folderMenu.Items.Add(new ToolStripSeparator());
                folderMenu.Items.Add(Command("Copiar", "Ctrl+C",
                                             () => CopyFolderToClipboard(folder, cut: false), folder != null));
                folderMenu.Items.Add(Command("Cortar", "Ctrl+X",
                                             () => CopyFolderToClipboard(folder, cut: true), folder != null));
                folderMenu.Items.Add(Command("Pegar", "Ctrl+V",
                                             () => PasteInto(folder), folder != null && FileClipboard.HasFiles));
                folderMenu.Items.Add(new ToolStripSeparator());
                folderMenu.Items.Add("Actualizar", null, (a, b) => _tree.RefreshSelected());
            };
            _tree.ContextMenuStrip = folderMenu;
        }

        private void WireEvents()
        {
            _tree.FolderChosen += (s, path) => Navigate(path);

            _grid.SelectionChanged += (s, e) => OnSelectionChanged();
            _grid.ItemActivated += (s, item) => ToggleFullPreview(true);
            _grid.ThumbnailSizeChangeRequested += (s, size) => SetThumbnailSize(size);

            _preview.CloseRequested += (s, e) => ToggleFullPreview(false);
            _preview.NavigateRequested += (s, delta) => MoveSelection(delta);
            _preview.ItemIsolated += (s, item) => SelectOnly(item);

            _zoomSlider.ValueChanged += (s, e) => SetThumbnailSize(_zoomSlider.Value);

            _treeSplitter.Moved += (s, delta) =>
            {
                _settings.TreeWidth = Clamp(_settings.TreeWidth + delta, Theme.Px(140), Width / 2);
                ArrangeChildren();
            };
            _sideSplitter.Moved += (s, delta) =>
            {
                // Se parte del ancho realmente pintado, no del guardado: mientras el
                // reparto es automático el guardado vale cero, y arrastrar daría un
                // salto brusco al empezar desde ahí.
                _settings.SidePanelWidth = Clamp(_sidePanelWidth - delta,
                                                 Theme.Px(240), Math.Max(Theme.Px(240), Width - Theme.Px(300)));
                ArrangeChildren();
            };
            _metadataSplitter.Moved += (s, delta) =>
            {
                int available = Math.Max(1, ContentBottom - ContentTop);
                int percent = _settings.MetadataSplitPercent - delta * 100 / available;
                _settings.MetadataSplitPercent = Clamp(percent, 20, 80);
                ArrangeChildren();
            };

            _metadataHeader.Toggled += (s, e) =>
            {
                _settings.ShowMetadataPanel = _metadataHeader.Expanded;
                ArrangeChildren();
                if (_metadataHeader.Expanded) RefreshPreview();
            };

            _grid.RenameRequested += RenameFile;
            _tree.FolderRenameRequested += RenameFolder;

            _grid.TipRequested += (s, item) => ShowTip(item);
            _grid.TipDismissed += (s, e) => _tip.HideTip();
            _preview.TipRequested += (s, item) => ShowTip(item);
            _preview.TipDismissed += (s, e) => _tip.HideTip();

            Deactivate += (s, e) => _tip.HideTip();

            _previewDebounce.Tick += (s, e) => { _previewDebounce.Stop(); RefreshPreview(); };

            _thumbnails.Completed += OnThumbnailCompleted;

            DragEnter += OnDragEnter;
            DragDrop += OnDragDrop;
        }

        private void ApplySettingsToControls()
        {
            _grid.ThumbnailSize = _settings.ThumbnailSize;
            _grid.ShowFileNames = _settings.ShowFileNames;
            _thumbnails.ApplyDevelop = _settings.ApplyDevelopSettings;
            _zoomSlider.SetValueSilently(_settings.ThumbnailSize);

            if (_settings.WindowX >= 0 && _settings.WindowY >= 0 &&
                IsOnAnyScreen(_settings.WindowX, _settings.WindowY))
                Location = new Point(_settings.WindowX, _settings.WindowY);
            else
                StartPosition = FormStartPosition.CenterScreen;

            // Nunca mayor que la pantalla donde va a aparecer: un tamaño guardado en
            // un monitor grande no puede dejar la ventana sin barra de título en uno
            // pequeño.
            Rectangle workingArea = Screen.FromPoint(Location).WorkingArea;
            Size = new Size(
                Math.Min(_settings.WindowWidth, workingArea.Width),
                Math.Min(_settings.WindowHeight, workingArea.Height));

            if (_settings.WindowMaximized) WindowState = FormWindowState.Maximized;
        }

        private static bool IsOnAnyScreen(int x, int y)
        {
            foreach (Screen screen in Screen.AllScreens)
                if (screen.WorkingArea.Contains(x + 40, y + 40)) return true;
            return false;
        }

        // ================================================================ ciclo de vida

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.ApplyDarkTitleBar(Handle);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);

            _tree.PopulateRoots();

            string start = StartFolder;
            if (string.IsNullOrEmpty(start) || !Directory.Exists(start))
                start = Environment.GetFolderPath(Environment.SpecialFolder.MyPictures);

            if (Directory.Exists(start)) Navigate(start);
            _grid.Focus();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            SaveSettings();
            base.OnFormClosing(e);
        }

        private void SaveSettings()
        {
            if (WindowState == FormWindowState.Normal)
            {
                _settings.WindowX = Location.X;
                _settings.WindowY = Location.Y;
                _settings.WindowWidth = Size.Width;
                _settings.WindowHeight = Size.Height;
            }
            _settings.WindowMaximized = WindowState == FormWindowState.Maximized;
            _settings.LastFolder = _currentFolder;
            _settings.ThumbnailSize = _grid.ThumbnailSize;
            _settings.ShowFileNames = _grid.ShowFileNames;
            _settings.Save();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _thumbnails.Completed -= OnThumbnailCompleted;
                _previewDebounce.Dispose();
                _ratingWriter.Dispose();
                _tip.Dispose();
                _thumbnails.Dispose();
            }
            base.Dispose(disposing);
        }

        // ================================================================ navegacion

        private void Navigate(string path, bool addToHistory = true)
        {
            if (string.IsNullOrEmpty(path)) return;

            try { path = Path.GetFullPath(path); }
            catch (Exception) { return; }

            if (!Directory.Exists(path))
            {
                _status.LeftText = "No se encuentra la carpeta";
                _status.Invalidate();
                return;
            }

            if (addToHistory && !string.Equals(path, _currentFolder, StringComparison.OrdinalIgnoreCase))
            {
                if (_historyIndex < _history.Count - 1)
                    _history.RemoveRange(_historyIndex + 1, _history.Count - _historyIndex - 1);
                _history.Add(path);
                _historyIndex = _history.Count - 1;
            }

            _currentFolder = path;
            _pathBox.Text = path;
            Text = $"{Path.GetFileName(path.TrimEnd('\\'))} — SilverSurfer";

            _tree.NavigateTo(path);
            _preview.Clear();
            _metadata.Clear();

            _grid.IsLoading = true;
            _status.LeftText = "Leyendo…";
            _status.Invalidate();

            // La enumeracion se hace fuera: en una unidad de red puede tardar
            // segundos y la ventana no debe quedarse congelada.
            int token = Interlocked.Increment(ref _scanToken);
            SortField field = _settings.SortField;
            bool ascending = _settings.SortAscending;

            ThreadPool.QueueUserWorkItem(_ =>
            {
                FolderModel model = FolderModel.Scan(path, field, ascending);
                if (!IsHandleCreated || IsDisposed) return;

                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (token != Volatile.Read(ref _scanToken)) return;
                        ApplyFolder(model);
                        LoadRatings(model, token);
                    }));
                }
                catch (Exception) { /* la ventana se esta cerrando */ }
            });
        }

        private void ApplyFolder(FolderModel model)
        {
            // Primero se invalida la cache: asi las miniaturas en vuelo de la
            // carpeta anterior se descartan en vez de instalarse sobre la nueva.
            _thumbnails.Reset();

            _grid.IsLoading = false;
            _grid.SetFolder(model);
            UpdateStatus();

            // Tras pegar se deja seleccionado lo que acaba de llegar: es lo que se va a
            // calificar o mandar a revelar acto seguido. Se consume aunque la carpeta
            // salga vacía, para que no se aplique a la siguiente que se abra.
            List<string> pasted = _selectAfterScan;
            _selectAfterScan = null;

            bool reselected = pasted != null && model.Count > 0 && SelectPaths(model, pasted);

            if (model.Count > 0 && !reselected)
            {
                // Al reiniciar para cambiar de modo se vuelve a la foto en la que se
                // estaba, no al principio de la carpeta. Vale una sola vez: a partir
                // de ahí, navegar se comporta como siempre.
                int index = 0;
                if (!string.IsNullOrEmpty(StartFile))
                {
                    int found = model.IndexOf(StartFile);
                    if (found >= 0) index = found;
                    StartFile = null;
                }

                _grid.Selection.SelectSingle(index);
                if (index > 0) _grid.EnsureVisible(index);
                _grid.Focus();
            }

            // El último, porque cualquier cambio de selección reescribe la barra de
            // estado con el recuento de la carpeta.
            if (_statusAfterScan != null)
            {
                ShowStatus(_statusAfterScan);
                _statusAfterScan = null;
            }
        }

        /// <summary>
        /// Deja seleccionadas esas rutas. Devuelve false si no hay ninguna en la
        /// carpeta —al pegar, el shell pudo renombrar por conflicto, o el usuario
        /// pudo omitir— y entonces se selecciona como siempre.
        /// </summary>
        private bool SelectPaths(FolderModel model, List<string> paths)
        {
            var indices = new List<int>(paths.Count);
            foreach (string path in paths)
            {
                int index = model.IndexOf(path);
                if (index >= 0) indices.Add(index);
            }
            if (indices.Count == 0) return false;

            indices.Sort();
            _grid.Selection.Replace(indices, indices[0], indices[0]);
            _grid.EnsureVisible(indices[0]);
            _grid.Focus();
            return true;
        }

        /// <summary>
        /// Lee las estrellas y etiquetas de los sidecars en segundo plano.
        ///
        /// Va después de pintar la rejilla y no antes: en una carpeta con seiscientos
        /// <c>.xmp</c> en una unidad de red esto cuesta casi un segundo, y no hay
        /// ninguna razón para que las miniaturas esperen a que termine. Las estrellas
        /// aparecen solas un instante después.
        /// </summary>
        private void LoadRatings(FolderModel model, int token)
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                List<FolderModel.RatingEntry> entries = model.ReadRatings();
                if (entries.Count == 0 || !IsHandleCreated || IsDisposed) return;

                try
                {
                    BeginInvoke((Action)(() =>
                    {
                        if (token != Volatile.Read(ref _scanToken)) return;

                        _grid.ApplyRatings(entries);
                        if (_settings.SortField == SortField.Rating ||
                            _settings.SortField == SortField.ColorLabel)
                            _grid.Resort(_settings.SortField, _settings.SortAscending);
                    }));
                }
                catch (Exception) { }
            });
        }

        private void OnBack()
        {
            if (_historyIndex <= 0) return;

            _historyIndex--;
            Navigate(_history[_historyIndex], addToHistory: false);
        }

        private void OnUp()
        {
            if (string.IsNullOrEmpty(_currentFolder)) return;

            try
            {
                DirectoryInfo parent = Directory.GetParent(_currentFolder);
                if (parent != null) Navigate(parent.FullName);
            }
            catch (Exception) { }
        }

        private void OnRefresh()
        {
            _tree.RefreshSelected();
            if (!string.IsNullOrEmpty(_currentFolder)) Navigate(_currentFolder, addToHistory: false);
        }

        private void OnPathBoxKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter) return;

            e.SuppressKeyPress = true;
            Navigate(_pathBox.Text.Trim());
            _grid.Focus();
        }

        /// <summary>Deja seleccionada sólo esa foto. Doble clic en el mosaico.</summary>
        private void SelectOnly(MediaItem item)
        {
            int index = _grid.Folder.IndexOf(item?.FilePath);
            if (index < 0) return;

            _grid.Selection.SelectSingle(index);
            _grid.EnsureVisible(index);
            _grid.Invalidate();
        }

        private void MoveSelection(int delta)
        {
            int count = _grid.Folder.Count;
            if (count == 0) return;

            int target = Clamp((_grid.Selection.Focus < 0 ? 0 : _grid.Selection.Focus) + delta, 0, count - 1);
            _grid.Selection.SelectSingle(target);
            _grid.EnsureVisible(target);
            _grid.Invalidate();
        }

        // ================================================================ seleccion

        private void OnSelectionChanged()
        {
            UpdateStatus();

            // Al recorrer la carpeta con las flechas no tiene sentido lanzar una
            // decodificacion por pulsacion: se espera a que el usuario se detenga.
            _previewDebounce.Stop();
            _previewDebounce.Start();
        }

        private void RefreshPreview()
        {
            List<MediaItem> selected = _grid.SelectedItems();
            MediaItem focused = _grid.FocusedItem;

            // Con varias fotos seleccionadas, el visor las reparte en mosaico. Si no
            // hay selección se cae a la que tenga el foco, y si tampoco la hay, a
            // nada — pasar una lista con un nulo dentro reventaría el visor.
            IList<MediaItem> toShow = selected;
            if (toShow.Count == 0) toShow = focused != null ? new[] { focused } : new MediaItem[0];
            _preview.ShowItems(toShow);

            // El panel completo sólo se alimenta si está desplegado: leer los EXIF
            // de cada foto por la que se pasa con las flechas, para no enseñarlos,
            // sería trabajo tirado.
            if (!_settings.ShowMetadataPanel) return;

            if (selected.Count > 1) _metadata.ShowMultiple(selected);
            else _metadata.ShowItem(focused);
        }

        /// <summary>Muestra el globo si la ventana sigue siendo la activa.</summary>
        private void ShowTip(MediaItem item)
        {
            if (item == null || !ContainsFocus && ActiveForm != this) { _tip.HideTip(); return; }
            _tip.ShowFor(item, MousePosition);
        }

        private void UpdateStatus()
        {
            FolderModel folder = _grid.Folder;
            int selected = _grid.Selection.Count;

            var text = new System.Text.StringBuilder(96);
            text.Append(folder.Count).Append(folder.Count == 1 ? " elemento" : " elementos");
            if (folder.RawCount > 0) text.Append("  ·  ").Append(folder.RawCount).Append(" RAW");
            if (selected > 0) text.Append("  ·  ").Append(selected).Append(" seleccionado").Append(selected == 1 ? "" : "s");
            if (folder.TotalBytes > 0) text.Append("  ·  ").Append(MediaItem.FormatSize(folder.TotalBytes));

            _status.LeftText = text.ToString();

            ExternalEditor editor = _settings.DefaultEditor;
            _status.RightText = editor != null ? "Enviar a: " + editor.DisplayName : "Sin editor configurado";
            _status.Invalidate();
        }

        private void OnThumbnailCompleted(ThumbnailCompletion completion)
        {
            if (!IsHandleCreated || IsDisposed) return;

            try
            {
                BeginInvoke((Action)(() =>
                {
                    if (_thumbnails.Install(completion) && completion.Target is MediaItem item)
                        _grid.NotifyThumbnailReady(item);
                }));
            }
            catch (Exception)
            {
                completion.Bitmap?.Dispose();
            }
        }

        // ================================================================ ordenes

        private void SetThumbnailSize(int size)
        {
            int clamped = Clamp(size, Settings.MinThumbnailSize, Settings.MaxThumbnailSize);
            _grid.ThumbnailSize = clamped;
            _zoomSlider.SetValueSilently(clamped);
            _settings.ThumbnailSize = clamped;
        }

        private void BuildSortMenu()
        {
            ToolStripItemCollection items = _sortButton.DropDown.Items;
            items.Clear();

            AddSortOption(items, "Nombre", SortField.Name);
            AddSortOption(items, "Fecha de modificación", SortField.DateModified);
            AddSortOption(items, "Tamaño", SortField.Size);
            AddSortOption(items, "Tipo", SortField.Type);
            items.Add(new ToolStripSeparator());
            AddSortOption(items, "Puntuación", SortField.Rating);
            AddSortOption(items, "Etiqueta de color", SortField.ColorLabel);

            items.Add(new ToolStripSeparator());

            var ascending = new ToolStripMenuItem("Ascendente") { Checked = _settings.SortAscending };
            ascending.Click += (s, e) =>
            {
                _settings.SortAscending = !_settings.SortAscending;
                _grid.Resort(_settings.SortField, _settings.SortAscending);
            };
            items.Add(ascending);
        }

        private void AddSortOption(ToolStripItemCollection items, string label, SortField field)
        {
            var item = new ToolStripMenuItem(label) { Checked = _settings.SortField == field };
            item.Click += (s, e) =>
            {
                // Al ordenar por estrellas lo que se quiere ver primero es lo mejor
                // valorado; al ordenar por color, lo etiquetado antes que lo suelto.
                if (_settings.SortField != field)
                {
                    if (field == SortField.Rating) _settings.SortAscending = false;
                    else if (field == SortField.ColorLabel) _settings.SortAscending = true;
                }

                _settings.SortField = field;
                _grid.Resort(field, _settings.SortAscending);
            };
            items.Add(item);
        }

        private void BuildViewMenu()
        {
            ToolStripItemCollection items = _viewButton.DropDown.Items;
            items.Clear();

            // Las cuatro primeras llevan atajo de una sola letra, la inicial de lo
            // que hacen: Árbol, Vista previa, Metadatos, Nombres.
            AddToggle(items, "Árbol de carpetas", "A", _settings.ShowFolderTree, ToggleFolderTree);
            AddToggle(items, "Panel de vista previa", "V", _settings.ShowSidePanel, TogglePreviewPanel);
            AddToggle(items, "Panel de metadatos", "M", _settings.ShowMetadataPanel, ToggleMetadataPanel);
            AddToggle(items, "Nombres de archivo", "N", _grid.ShowFileNames, ToggleFileNames);

            items.Add(new ToolStripSeparator());
            AddToggle(items, "Revelar el RAW desde el sensor", "D",
                      _settings.DevelopRawWithCodec, ToggleRawDevelop);

            items.Add(new ToolStripSeparator());
            items.Add("Girar a la izquierda", null, (s, e) => RotateSelection(false))
                .Text = "Girar a la izquierda        L";
            items.Add("Girar a la derecha", null, (s, e) => RotateSelection(true))
                .Text = "Girar a la derecha        R";
            items.Add("Vista grande (Intro)", null, (s, e) => ToggleFullPreview(true));
        }

        /// <summary>Pasa al otro modo. Son dos, así que no hace falta más.</summary>
        private void ToggleAppearance()
            => ChangeTheme(Theme.Preset.IsDark ? ThemePreset.Light : ThemePreset.Dark);

        /// <summary>
        /// Cambia de modo reiniciando el programa.
        ///
        /// No es pereza: el modo claro u oscuro de las barras nativas se fija en el
        /// proceso antes de crear la primera ventana, y el fondo con el que se
        /// componen las miniaturas transparentes va grabado en la caché de disco.
        /// Repintar en caliente dejaría media interfaz del diseño anterior. Reiniciar
        /// cuesta trescientas milésimas y no deja nada a medias.
        /// </summary>
        private void ChangeTheme(int index)
        {
            if (index == _settings.ThemeIndex) return;

            _settings.ThemeIndex = index;

            int focus = _grid.Selection.Focus;
            if (_grid.Folder != null && focus >= 0 && focus < _grid.Folder.Count)
                RestartAnchor = _grid.Folder.Items[focus].FilePath;

            RestartRequested = true;
            Close();
        }

        /// <summary>El programa se ha cerrado para volver a abrirse, no para terminar.</summary>
        public bool RestartRequested { get; private set; }

        /// <summary>
        /// Foto en la que estaba el foco al reiniciar. Alternar entre claro y oscuro
        /// no debe costar el sitio: en una carpeta de cuatrocientas, volver al
        /// principio es peor que el propio cambio de color.
        /// </summary>
        public string RestartAnchor { get; private set; }

        // ---------------------------------------------------------------- paneles

        /// <summary>
        /// Activa o desactiva la aplicación de los ajustes de Camera Raw.
        ///
        /// Se descarta la caché en memoria y se vuelve a pedir todo: las versiones
        /// con y sin revelado tienen claves distintas en la caché de disco, así que
        /// alternar entre ambas es instantáneo a partir de la segunda vez.
        /// </summary>
        private void ToggleDevelop(bool enabled)
        {
            if (_settings.ApplyDevelopSettings == enabled) return;

            _settings.ApplyDevelopSettings = enabled;
            _thumbnails.ApplyDevelop = enabled;
            _developButton.Checked = enabled;

            _thumbnails.Reset();
            _grid.ResetThumbnails();

            _preview.Reload();
            _status.LeftText = enabled
                ? "Mostrando los ajustes del .xmp"
                : "Mostrando la vista previa original de la cámara";
            _status.Invalidate();
        }

        private void ToggleFolderTree()
        {
            _settings.ShowFolderTree = !_settings.ShowFolderTree;
            ArrangeChildren();
        }

        private void TogglePreviewPanel()
        {
            _settings.ShowSidePanel = !_settings.ShowSidePanel;
            ArrangeChildren();
            if (_settings.ShowSidePanel) RefreshPreview();
        }

        private void ToggleMetadataPanel()
        {
            _settings.ShowMetadataPanel = !_settings.ShowMetadataPanel;
            _metadataHeader.Expanded = _settings.ShowMetadataPanel;

            // El panel cuelga de la columna del árbol: sin árbol no hay dónde ponerlo.
            if (_settings.ShowMetadataPanel) _settings.ShowFolderTree = true;

            ArrangeChildren();
            if (_settings.ShowMetadataPanel) RefreshPreview();
        }

        private void ToggleFileNames()
        {
            _grid.ShowFileNames = !_grid.ShowFileNames;
            _settings.ShowFileNames = _grid.ShowFileNames;
        }

        /// <summary>
        /// Revelar el negativo para aplicarle el balance de blancos del sidecar.
        /// Sólo afecta a la vista grande; las miniaturas siguen saliendo de la vista
        /// previa embebida, que es lo que las mantiene instantáneas.
        /// </summary>
        private void ToggleRawDevelop()
        {
            _settings.DevelopRawWithCodec = !_settings.DevelopRawWithCodec;
            _preview.Reload();

            _status.LeftText = _settings.DevelopRawWithCodec
                ? "Revelando el RAW para aplicar el balance de blancos (más lento)"
                : "Usando la vista previa de la cámara (sin balance de blancos del .xmp)";
            _status.Invalidate();
        }

        /// <summary>Submenú de estrellas, con su atajo a la vista.</summary>
        private ToolStripMenuItem BuildRatingMenu()
        {
            var root = new ToolStripMenuItem("Calificación");
            MediaItem focused = _grid.FocusedItem;

            for (int stars = Ratings.Max; stars >= 1; stars--)
            {
                int value = stars;
                var item = new ToolStripMenuItem(new string('★', stars))
                {
                    ShortcutKeyDisplayString = "Ctrl+" + stars,
                    Checked = focused != null && focused.Rating == stars
                };
                item.Click += (s, e) => ApplyRating(value);
                root.DropDownItems.Add(item);
            }

            root.DropDownItems.Add(new ToolStripSeparator());
            var clear = new ToolStripMenuItem("Sin estrellas") { ShortcutKeyDisplayString = "Ctrl+0" };
            clear.Click += (s, e) => ApplyRating(0);
            root.DropDownItems.Add(clear);

            return root;
        }

        /// <summary>Submenú de etiquetas, con el color y su significado.</summary>
        private ToolStripMenuItem BuildLabelMenu()
        {
            var root = new ToolStripMenuItem("Etiqueta de color");
            MediaItem focused = _grid.FocusedItem;

            for (int label = 1; label <= ColorLabels.Count; label++)
            {
                int value = label;
                var item = new ToolStripMenuItem(ColorLabels.Describe(label))
                {
                    ShortcutKeyDisplayString = "Ctrl+Mayús+" + (label == ColorLabels.Count ? 0 : label),
                    Checked = focused != null && focused.ColorLabel == label,
                    Image = LabelSwatch(label)
                };
                item.Click += (s, e) => ApplyLabel(value);
                root.DropDownItems.Add(item);
            }

            root.DropDownItems.Add(new ToolStripSeparator());
            var clear = new ToolStripMenuItem("Sin etiqueta");
            clear.Click += (s, e) => ApplyLabel(ColorLabels.None);
            root.DropDownItems.Add(clear);

            root.DropDownItems.Insert(0, new ToolStripSeparator());
            root.DropDownItems.RemoveAt(0);
            return root;
        }

        /// <summary>Cuadradito de color para el menú.</summary>
        private static Image LabelSwatch(int label)
        {
            int size = Theme.Px(12);
            var bitmap = new Bitmap(size, size);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Transparent);
                Glyphs.DrawLabelChip(graphics, new Rectangle(Theme.Px(2), Theme.Px(2),
                                                             size - Theme.Px(4), size - Theme.Px(4)), label);
            }
            return bitmap;
        }

        /// <summary>Orden de menú con su atajo a la derecha, como en el Explorador.</summary>
        private static ToolStripMenuItem Command(string text, string shortcut, Action action, bool enabled = true)
        {
            var item = new ToolStripMenuItem(text)
            {
                ShortcutKeyDisplayString = shortcut,
                Enabled = enabled
            };
            item.Click += (s, e) => action();
            return item;
        }

        private static void AddToggle(ToolStripItemCollection items, string label, string shortcut,
                                      bool state, Action apply)
        {
            var item = new ToolStripMenuItem(label)
            {
                Checked = state,
                ShortcutKeyDisplayString = shortcut
            };
            item.Click += (s, e) => apply();
            items.Add(item);
        }

        private void BuildSendToMenu(ToolStripItemCollection items)
        {
            items.Clear();

            if (_settings.Editors.Count == 0)
            {
                var configure = new ToolStripMenuItem("Configurar aplicaciones…");
                configure.Click += (s, e) => OnSettings();
                items.Add(configure);
                return;
            }

            for (int i = 0; i < _settings.Editors.Count; i++)
            {
                ExternalEditor editor = _settings.Editors[i];
                var item = new ToolStripMenuItem(editor.DisplayName) { Enabled = editor.Exists };
                if (i == _settings.DefaultEditorIndex) item.Font = Theme.UiFontBold;

                ExternalEditor captured = editor;
                item.Click += (s, e) => SendTo(captured);
                items.Add(item);
            }
        }

        private void SendTo(ExternalEditor editor)
        {
            List<MediaItem> selected = _grid.SelectedItems();
            if (selected.Count == 0) return;

            var paths = new List<string>(selected.Count);
            foreach (MediaItem item in selected) paths.Add(item.FilePath);

            _status.LeftText = $"Enviando {paths.Count} archivo{(paths.Count == 1 ? "" : "s")} a {editor.DisplayName}…";
            _status.Invalidate();
            Application.DoEvents();

            if (!EditorLauncher.Launch(editor, paths, out string error))
                MessageBox.Show(this, error, "No se ha podido enviar",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);

            UpdateStatus();
        }

        // ================================================================ clasificación

        /// <summary>Pone las mismas estrellas a toda la selección.</summary>
        private void ApplyRating(int rating)
        {
            rating = Ratings.Clamp(rating);
            foreach (MediaItem item in _grid.SelectedItems())
            {
                if (item.Rating == rating) continue;
                item.Rating = rating;
                PersistClassification(item);
            }
            AfterClassificationChanged(rating == 0
                ? "Sin estrellas"
                : $"{rating} estrella{(rating == 1 ? "" : "s")}");
        }

        /// <summary>
        /// Pone la etiqueta a toda la selección. Repetir la misma la quita, que es
        /// como se comportan Bridge y Lightroom y evita tener que buscar un atajo
        /// aparte sólo para borrar.
        /// </summary>
        private void ApplyLabel(int label)
        {
            List<MediaItem> selected = _grid.SelectedItems();
            if (selected.Count == 0) return;

            bool alreadyAll = true;
            foreach (MediaItem item in selected)
                if (item.ColorLabel != label) { alreadyAll = false; break; }

            int target = alreadyAll ? ColorLabels.None : label;

            foreach (MediaItem item in selected)
            {
                if (item.ColorLabel == target) continue;
                item.ColorLabel = target;
                PersistClassification(item);
            }
            AfterClassificationChanged(target == ColorLabels.None
                ? "Etiqueta quitada"
                : ColorLabels.Describe(target));
        }

        // ================================================================ renombrar

        /// <summary>
        /// Renombra una foto. Devuelve la ruta nueva, o null si no se ha podido.
        /// </summary>
        private string RenameFile(MediaItem item, string newName)
        {
            if (!Renamer.RenameFile(item.FilePath, newName, item.IsRaw, out string newPath, out string error))
            {
                MessageBox.Show(this, error, "No se ha podido renombrar",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }

            item.UpdatePath(newPath);

            // La ruta forma parte de la clave de la caché, así que la miniatura ya
            // cargada se conserva pero la de disco se regenerará con la clave nueva.
            _status.LeftText = $"Renombrado a {item.FileName}";
            _status.Invalidate();
            _metadata.RefreshRows();
            return newPath;
        }

        /// <summary>
        /// Renombra una carpeta. Si estábamos dentro de ella, se sigue a la ruta
        /// nueva en vez de dejar la vista apuntando a algo que ya no existe.
        /// </summary>
        private string RenameFolder(string path, string newName)
        {
            if (!Renamer.RenameFolder(path, newName, out string newPath, out string error))
            {
                MessageBox.Show(this, error, "No se ha podido renombrar la carpeta",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return null;
            }

            bool wasInside = !string.IsNullOrEmpty(_currentFolder) &&
                             _currentFolder.StartsWith(path.TrimEnd(Path.DirectorySeparatorChar),
                                                       StringComparison.OrdinalIgnoreCase);

            if (wasInside)
            {
                string tail = _currentFolder.Substring(path.TrimEnd(Path.DirectorySeparatorChar).Length)
                                            .TrimStart(Path.DirectorySeparatorChar);
                Navigate(Path.Combine(newPath, tail), addToHistory: false);
            }

            _status.LeftText = $"Carpeta renombrada a {Path.GetFileName(newPath)}";
            _status.Invalidate();
            return newPath;
        }

        /// <summary>Abre el editor de nombre donde corresponda según lo que tenga el foco.</summary>
        private void BeginRename()
        {
            if (_tree.Focused) _tree.BeginRenameFolder();
            else _grid.BeginRename();
        }

        /// <summary>
        /// Gira la selección noventa grados y lo guarda al momento.
        ///
        /// La imagen se gira en memoria en el acto —miniaturas y vista previa— y el
        /// archivo se reescribe en segundo plano. Así responde en el mismo fotograma
        /// aunque haya cuarenta fotos seleccionadas en una unidad de red.
        /// </summary>
        private void RotateSelection(bool clockwise)
        {
            List<MediaItem> selected = _grid.SelectedItems();
            if (selected.Count == 0) return;

            var rotated = new List<MediaItem>(selected.Count);
            int skipped = 0;

            foreach (MediaItem item in selected)
            {
                if (Formats.OrientationStore.StorageFor(item.FilePath) ==
                    Formats.OrientationStore.Storage.None)
                {
                    skipped++;
                    continue;
                }

                rotated.Add(item);
                PersistRotation(item, clockwise);
            }

            if (rotated.Count > 0)
            {
                _grid.RotateThumbnails(rotated, clockwise);
                _preview.RotateDisplayed(rotated, clockwise);
                _tip.HideTip();
            }

            _status.LeftText = BuildRotationMessage(rotated.Count, skipped, clockwise);
            _status.Invalidate();
        }

        private static string BuildRotationMessage(int rotated, int skipped, bool clockwise)
        {
            if (rotated == 0)
                return skipped > 0
                    ? "Este formato no guarda la orientación"
                    : "No hay nada seleccionado";

            string direction = clockwise ? "a la derecha" : "a la izquierda";
            string message = rotated == 1
                ? $"Girada {direction}"
                : $"{rotated} fotos giradas {direction}";

            if (skipped > 0) message += $"   ·   {skipped} sin orientación que guardar";
            return message;
        }

        /// <summary>
        /// Escribe la nueva orientación fuera del hilo de interfaz.
        ///
        /// La cola es FIFO y de un solo hilo, así que dos pulsaciones seguidas se
        /// componen bien: la segunda lee lo que dejó escrito la primera. Al terminar
        /// se refresca la fecha del archivo, que entra en la clave de la caché de
        /// miniaturas; sin eso, al desalojarse la miniatura volvería la vieja.
        /// </summary>
        private void PersistRotation(MediaItem item, bool clockwise)
        {
            string path = item.FilePath;

            _ratingWriter.Submit(null, _ratingWriter.Generation, () =>
            {
                int current = Formats.OrientationStore.Read(path);
                int next = clockwise ? Rotation.RotateRight(current) : Rotation.RotateLeft(current);

                if (!Formats.OrientationStore.Write(path, next, out string error))
                {
                    Log.Warn($"No se ha podido girar {path}: {error}");
                    ReportClassificationFailure(path, error);
                    return;
                }

                DateTime modified;
                try { modified = new FileInfo(path).LastWriteTimeUtc; }
                catch (Exception) { return; }

                Post(() => item.ModifiedUtc = modified);
            });
        }

        /// <summary>Ejecuta algo en el hilo de interfaz, si la ventana sigue viva.</summary>
        private void Post(Action action)
        {
            if (!IsHandleCreated || IsDisposed) return;
            try { BeginInvoke(action); }
            catch (Exception) { }
        }

        private void AfterClassificationChanged(string message)
        {
            _grid.Invalidate();
            _metadata.RefreshRows();
            _tip.HideTip();

            // La barra de estado enseña lo que se acaba de aplicar y vuelve a su
            // contenido normal en cuanto cambie la selección.
            _status.LeftText = message;
            _status.Invalidate();
        }

        /// <summary>
        /// Escribe el sidecar fuera del hilo de interfaz. Calificar cuarenta fotos
        /// seguidas no puede bloquear la rejilla mientras se tocan cuarenta ficheros.
        /// </summary>
        private void PersistClassification(MediaItem item)
        {
            string path = item.FilePath;
            bool isRaw = item.IsRaw;
            int rating = item.Rating;
            int label = item.ColorLabel;
            LabelNaming naming = _settings.LabelNaming;

            _ratingWriter.Submit(null, _ratingWriter.Generation, () =>
            {
                if (Formats.XmpSidecar.Write(path, isRaw, rating, label, naming, out string error)) return;

                Log.Warn($"No se ha podido guardar la clasificación de {path}: {error}");
                ReportClassificationFailure(path, error);
            });
        }

        private void ReportClassificationFailure(string path, string error)
        {
            if (!IsHandleCreated || IsDisposed) return;

            try
            {
                BeginInvoke((Action)(() =>
                {
                    _status.LeftText = $"No se ha podido guardar la clasificación de {Path.GetFileName(path)}";
                    _status.RightText = error;
                    _status.Invalidate();
                }));
            }
            catch (Exception) { }
        }

        private void OnOpenWithDefault()
        {
            MediaItem item = _grid.FocusedItem;
            if (item != null) EditorLauncher.OpenWithDefault(item.FilePath);
        }

        private void OnRevealInExplorer()
        {
            MediaItem item = _grid.FocusedItem;
            EditorLauncher.RevealInExplorer(item != null ? item.FilePath : _currentFolder);
        }

        private void OnCopyPath()
        {
            List<MediaItem> selected = _grid.SelectedItems();
            if (selected.Count == 0) return;

            var text = new System.Text.StringBuilder();
            foreach (MediaItem item in selected) text.AppendLine(item.FilePath);

            try { Clipboard.SetText(text.ToString().TrimEnd()); }
            catch (Exception ex) { Log.Error("MainForm.OnCopyPath", ex); }
        }

        // ================================================================ portapapeles

        /// <summary>
        /// Copia o corta al portapapeles lo que esté en primer plano: las fotos
        /// seleccionadas, o la carpeta del árbol si es él quien tiene el foco.
        ///
        /// Va en el formato del Explorador, así que lo copiado aquí se pega allí
        /// —y en cualquier otro programa— sin más.
        /// </summary>
        private void CopyToClipboard(bool cut)
        {
            if (_tree.Focused)
            {
                CopyFolderToClipboard(_tree.SelectedFolder, cut);
                return;
            }

            List<MediaItem> selected = _grid.SelectedItems();
            if (selected.Count == 0) return;

            var paths = new List<string>(selected.Count);
            foreach (MediaItem item in selected) paths.Add(item.FilePath);

            List<string> all = FileClipboard.WithSidecars(paths);
            if (!FileClipboard.Put(all, cut))
            {
                ShowStatus("Otro programa tiene ocupado el portapapeles");
                return;
            }

            // La marca desvaída es lo único que se ve de un corte hasta que se pega.
            _grid.SetCutMarks(cut ? paths : null);

            bool one = selected.Count == 1;
            string subject = one ? "1 foto" : $"{selected.Count} fotos";
            string message = cut
                ? $"{subject} {(one ? "cortada: se mueve al pegarla" : "cortadas: se mueven al pegarlas")}"
                : $"{subject} {(one ? "copiada" : "copiadas")} al portapapeles";

            int sidecars = all.Count - paths.Count;
            if (sidecars > 0) message += sidecars == 1 ? " (con su .xmp)" : " (con sus .xmp)";

            ShowStatus(message);
        }

        /// <summary>Copia o corta una carpeta entera, desde el árbol.</summary>
        private void CopyFolderToClipboard(string folder, bool cut)
        {
            if (string.IsNullOrEmpty(folder)) return;

            if (!FileClipboard.Put(new List<string> { folder }, cut))
            {
                ShowStatus("Otro programa tiene ocupado el portapapeles");
                return;
            }

            _grid.SetCutMarks(null);
            ShowStatus($"Carpeta «{FolderLabel(folder)}» {(cut ? "cortada" : "copiada")}");
        }

        /// <summary>
        /// Pega en esa carpeta lo que haya en el portapapeles.
        ///
        /// El trabajo lo hace el shell —progreso, conflictos de nombre, permisos,
        /// deshacer—, así que aquí sólo quedan dos decisiones: qué archivos de la
        /// lista siguen existiendo, y qué significa pegar en la carpeta de la que
        /// salieron.
        /// </summary>
        private void PasteInto(string folder)
        {
            if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
            {
                ShowStatus("No hay ninguna carpeta donde pegar");
                return;
            }

            if (!FileClipboard.TryGetFiles(out List<string> sources, out bool move))
            {
                ShowStatus("En el portapapeles no hay archivos");
                return;
            }

            // El portapapeles puede llevar puesto media hora: lo que ya no existe se
            // descarta sin ruido, en vez de hacer fallar el pegado entero.
            var live = new List<string>(sources.Count);
            foreach (string source in sources)
                if (File.Exists(source) || Directory.Exists(source)) live.Add(source);

            if (live.Count == 0)
            {
                ShowStatus("Los archivos del portapapeles ya no están donde estaban");
                return;
            }

            bool duplicating = false;
            if (move)
            {
                // Mover algo a la carpeta en la que ya está no es nada.
                live.RemoveAll(path => IsInside(path, folder));
                if (live.Count == 0)
                {
                    ShowStatus("Ya están en esta carpeta");
                    _grid.SetCutMarks(null);
                    FileClipboard.Clear();
                    return;
                }
            }
            else
            {
                // Copiar en la misma carpeta es duplicar, y entonces «ya existe» no es
                // un conflicto que consultar: es lo que se ha pedido.
                foreach (string path in live)
                    if (IsInside(path, folder)) { duplicating = true; break; }
            }

            string error;
            ShellFileOperations.Result result = move
                ? ShellFileOperations.MoveInto(Handle, live, folder, out error)
                : ShellFileOperations.CopyInto(Handle, live, folder, duplicating, out error);

            if (result == ShellFileOperations.Result.Failed)
            {
                // No se sale sin releer: un fallo a mitad de una tanda deja hechos los
                // primeros archivos, y la vista tiene que reflejarlo.
                MessageBox.Show(this, error, move ? "No se ha podido mover" : "No se ha podido copiar",
                                MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            else
            {
                if (move)
                {
                    // Lo cortado ya no está en el origen: sobran el portapapeles y la marca.
                    FileClipboard.Clear();
                    _grid.SetCutMarks(null);
                }

                // Cancelar a media copia deja hecho lo que ya estuviera hecho, así que la
                // carpeta se relee igual. El aviso espera a que termine esa relectura.
                _statusAfterScan = result == ShellFileOperations.Result.Cancelled
                    ? "Cancelado"
                    : PasteMessage(CountWithoutSidecars(live), move, folder);

                // Dejar seleccionado lo recién llegado sólo tiene sentido si ha caído en
                // la carpeta que está a la vista.
                if (string.Equals(folder, _currentFolder, StringComparison.OrdinalIgnoreCase))
                    _selectAfterScan = TargetPaths(live, folder);
            }

            // Se relee siempre la carpeta a la vista aunque el destino fuese otra: si
            // ha sido un corte, la de origen también ha cambiado. Y si la carpeta en la
            // que estábamos era justo la que se acaba de mover, se sigue al destino en
            // vez de quedarse mirando una ruta que ya no existe.
            _tree.RefreshSelected();
            Navigate(!string.IsNullOrEmpty(_currentFolder) && Directory.Exists(_currentFolder)
                ? _currentFolder
                : folder, addToHistory: false);
        }

        private static string PasteMessage(int count, bool move, string folder)
        {
            string subject = count == 1 ? "1 archivo" : count + " archivos";
            string verb = move
                ? count == 1 ? "movido" : "movidos"
                : count == 1 ? "copiado" : "copiados";

            return $"{subject} {verb} en {FolderLabel(folder)}";
        }

        /// <summary>¿Está esto directamente dentro de esa carpeta?</summary>
        private static bool IsInside(string path, string folder)
        {
            try
            {
                string parent = Path.GetDirectoryName(path.TrimEnd(Path.DirectorySeparatorChar));
                return parent != null && string.Equals(
                    parent.TrimEnd(Path.DirectorySeparatorChar),
                    folder.TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception)
            {
                return false;
            }
        }

        /// <summary>Dónde va a quedar cada cosa, para reseleccionarla después de pegar.</summary>
        private static List<string> TargetPaths(IList<string> sources, string folder)
        {
            var targets = new List<string>(sources.Count);
            foreach (string source in sources)
            {
                if (IsSidecar(source)) continue;
                try { targets.Add(Path.Combine(folder, Path.GetFileName(source.TrimEnd(Path.DirectorySeparatorChar)))); }
                catch (ArgumentException) { }
            }
            return targets;
        }

        /// <summary>
        /// Cuenta sin los sidecars: anunciar «ocho archivos» cuando se han pegado
        /// cuatro fotos y sus cuatro <c>.xmp</c> confunde más de lo que informa.
        /// </summary>
        private static int CountWithoutSidecars(IList<string> paths)
        {
            int count = 0;
            foreach (string path in paths)
                if (!IsSidecar(path)) count++;
            return count;
        }

        private static bool IsSidecar(string path)
            => path.EndsWith(".xmp", StringComparison.OrdinalIgnoreCase);

        /// <summary>Nombre de la carpeta para los mensajes; en la raíz, la unidad.</summary>
        private static string FolderLabel(string folder)
        {
            string name = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar));
            return string.IsNullOrEmpty(name) ? folder : name;
        }

        private void ShowStatus(string text)
        {
            _status.LeftText = text;
            _status.Invalidate();
        }

        private void OnSettings()
        {
            using (var dialog = new SettingsDialog(_settings, _store))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                _thumbnails.SetMemoryBudget(_settings.MemoryBudgetMB);
                _settings.Save();
                UpdateStatus();
            }
        }

        private void ToggleFullPreview(bool enabled)
        {
            if (_fullPreview == enabled) return;
            if (enabled && _grid.FocusedItem == null) return;

            _fullPreview = enabled;
            _preview.FullScreen = enabled;

            if (enabled)
            {
                // El visor ya tiene la selección puesta; sólo cambia de sitio.
                _preview.Visible = true;
                _preview.BringToFront();
                _preview.Focus();
            }
            else
            {
                _grid.Focus();
            }

            ArrangeChildren();
            _preview.Invalidate();
        }

        // ================================================================ arrastrar y soltar

        private void OnDragEnter(object sender, DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Link : DragDropEffects.None;
        }

        private void OnDragDrop(object sender, DragEventArgs e)
        {
            if (!(e.Data.GetData(DataFormats.FileDrop) is string[] paths) || paths.Length == 0) return;

            string target = paths[0];
            try
            {
                if (File.Exists(target)) target = Path.GetDirectoryName(target);
                if (Directory.Exists(target)) Navigate(target);
            }
            catch (Exception) { }
        }

        // ================================================================ teclado

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            switch (keyData)
            {
                case Keys.F2:
                    BeginRename();
                    return true;

                case Keys.F5:
                    OnRefresh();
                    return true;

                case Keys.Alt | Keys.Left:
                    OnBack();
                    return true;

                case Keys.Back:
                    if (IsTypingText) break;
                    OnUp();
                    return true;

                case Keys.F11:
                    ToggleFullPreview(!_fullPreview);
                    return true;

                case Keys.Escape:
                    if (!_fullPreview) break;
                    ToggleFullPreview(false);
                    return true;

                case Keys.Control | Keys.L:
                    _pathBox.Focus();
                    _pathBox.SelectAll();
                    return true;

                case Keys.Control | Keys.Oemcomma:
                    OnSettings();
                    return true;

                // Portapapeles. Si hay un nombre a medio escribir el atajo es del
                // cuadro de texto, no de los archivos: se deja pasar.
                case Keys.Control | Keys.C:
                    if (IsEditingText) break;
                    CopyToClipboard(cut: false);
                    return true;

                case Keys.Control | Keys.X:
                    if (IsEditingText) break;
                    CopyToClipboard(cut: true);
                    return true;

                case Keys.Control | Keys.V:
                    if (IsEditingText) break;
                    PasteInto(_currentFolder);
                    return true;

                case Keys.Control | Keys.Enter:
                {
                    ExternalEditor editor = _settings.DefaultEditor;
                    if (editor != null) SendTo(editor);
                    return true;
                }
            }

            // Teclas sueltas para mostrar y ocultar paneles: A(rbol), V(ista previa),
            // M(etadatos), N(ombres). Sin modificador, así que hay que asegurarse de
            // que nadie esté escribiendo — si no, teclear una ruta con una «a»
            // haría desaparecer el árbol, y renombrar sería imposible.
            if (!IsTypingText && !_grid.IsRenaming && (keyData & Keys.Modifiers) == Keys.None)
            {
                switch (keyData & Keys.KeyCode)
                {
                    case Keys.A: ToggleFolderTree(); return true;
                    case Keys.V: TogglePreviewPanel(); return true;
                    case Keys.M: ToggleMetadataPanel(); return true;
                    case Keys.N: ToggleFileNames(); return true;
                    case Keys.D: ToggleRawDevelop(); return true;

                    // Girar la selección, con guardado inmediato.
                    case Keys.L: RotateSelection(clockwise: false); return true;
                    case Keys.R: RotateSelection(clockwise: true); return true;
                }
            }

            // Control+Mayús+dígito: etiqueta de color. Se comprueba antes que la
            // calificación porque Control+Mayús+1 también satisface Control+1.
            if (TryDigit(keyData, Keys.Control | Keys.Shift, out int labelDigit))
            {
                ApplyLabel(labelDigit == 0 ? ColorLabels.Count : labelDigit);
                return true;
            }

            // Control+dígito: estrellas. El cero las quita.
            if (TryDigit(keyData, Keys.Control, out int ratingDigit) && ratingDigit <= Ratings.Max)
            {
                ApplyRating(ratingDigit);
                return true;
            }

            return base.ProcessCmdKey(ref message, keyData);
        }

        /// <summary>Hay un campo de texto con el foco, así que las teclas son suyas.</summary>
        private bool IsTypingText => _pathBox.Focused || ActiveControl is TextBoxBase;

        /// <summary>
        /// Como <see cref="IsTypingText"/> pero contando también los dos editores de
        /// nombre: el de la rejilla y el del árbol, que es del propio TreeView y no
        /// aparece como control con el foco.
        /// </summary>
        private bool IsEditingText => IsTypingText || _grid.IsRenaming || _tree.LabelEdit;

        /// <summary>
        /// Reconoce un dígito con los modificadores exactos indicados, tanto de la
        /// fila superior como del teclado numérico.
        /// </summary>
        internal static bool TryDigit(Keys keyData, Keys modifiers, out int digit)
        {
            digit = -1;
            if ((keyData & Keys.Modifiers) != modifiers) return false;

            Keys code = keyData & Keys.KeyCode;
            if (code >= Keys.D0 && code <= Keys.D9) digit = code - Keys.D0;
            else if (code >= Keys.NumPad0 && code <= Keys.NumPad9) digit = code - Keys.NumPad0;
            else return false;

            return true;
        }

        // ================================================================ disposicion

        private int ContentTop => _toolbar.Height;
        private int ContentBottom => ClientSize.Height - Theme.StatusBarHeight;

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            ArrangeChildren();
        }

        /// <summary>
        /// Reparto de la ventana en una sola pasada, sin contenedores anidados.
        /// El modo pantalla completa no es un estado aparte: es el visor ocupando
        /// otro rectangulo.
        /// </summary>
        private void ArrangeChildren()
        {
            if (ClientSize.Width <= 0 || ClientSize.Height <= 0) return;

            _toolbar.Bounds = new Rectangle(0, 0, ClientSize.Width, Theme.ToolbarHeight);
            _status.Bounds = new Rectangle(0, ContentBottom, ClientSize.Width, Theme.StatusBarHeight);
            LayoutToolbar();

            int top = ContentTop;
            int height = Math.Max(0, ContentBottom - top);

            if (_fullPreview)
            {
                _tree.Visible = _treeSplitter.Visible = false;
                _grid.Visible = _sideSplitter.Visible = false;
                _metadata.Visible = _metadataSplitter.Visible = _metadataHeader.Visible = false;

                _preview.Visible = true;
                _preview.Bounds = new Rectangle(0, top, ClientSize.Width, height);
                return;
            }

            // --- columna izquierda: árbol arriba, metadatos plegables abajo -------
            int left = 0;
            bool showTree = _settings.ShowFolderTree;
            _tree.Visible = _treeSplitter.Visible = showTree;
            _metadataHeader.Visible = showTree;
            _metadata.Visible = showTree && _settings.ShowMetadataPanel;
            _metadataSplitter.Visible = _metadata.Visible;

            if (showTree)
            {
                int treeWidth = Clamp(_settings.TreeWidth, Theme.Px(140),
                                      Math.Max(Theme.Px(140), ClientSize.Width / 2));

                int headerHeight = Theme.PanelHeaderHeight;
                int metadataHeight = 0;
                int splitterHeight = 0;

                if (_metadata.Visible)
                {
                    splitterHeight = Theme.SplitterThickness;
                    metadataHeight = Clamp(height * _settings.MetadataSplitPercent / 100,
                                           Theme.Px(90),
                                           Math.Max(Theme.Px(90), height - headerHeight - Theme.Px(120)));
                }

                int treeHeight = Math.Max(0, height - headerHeight - splitterHeight - metadataHeight);

                _tree.Bounds = new Rectangle(0, top, treeWidth, treeHeight);

                int y = top + treeHeight;
                if (splitterHeight > 0)
                {
                    _metadataSplitter.Bounds = new Rectangle(0, y, treeWidth, splitterHeight);
                    y += splitterHeight;
                }

                _metadataHeader.Bounds = new Rectangle(0, y, treeWidth, headerHeight);
                y += headerHeight;

                if (metadataHeight > 0)
                    _metadata.Bounds = new Rectangle(0, y, treeWidth, metadataHeight);

                _treeSplitter.Bounds = new Rectangle(treeWidth, top, Theme.SplitterThickness, height);
                left = treeWidth + Theme.SplitterThickness;
            }

            // --- columna derecha: sólo la vista previa ----------------------------
            int right = ClientSize.Width;
            bool showSide = _settings.ShowSidePanel;
            _preview.Visible = _sideSplitter.Visible = showSide;

            if (showSide)
            {
                int available = Math.Max(0, ClientSize.Width - left - Theme.SplitterThickness);
                int minimum = Theme.Px(240);
                int maximum = Math.Max(minimum, available - Theme.Px(240));

                // Cero significa «lo mismo que la rejilla»: se reparte a partes
                // iguales y sigue haciéndolo al cambiar el tamaño de la ventana.
                // En cuanto el usuario arrastra el divisor, manda su medida.
                _sidePanelWidth = Clamp(
                    _settings.SidePanelWidth > 0 ? _settings.SidePanelWidth : available / 2,
                    minimum, maximum);

                int sideWidth = _sidePanelWidth;
                int sideLeft = ClientSize.Width - sideWidth;

                _sideSplitter.Bounds = new Rectangle(sideLeft - Theme.SplitterThickness, top,
                                                     Theme.SplitterThickness, height);
                _preview.Bounds = new Rectangle(sideLeft, top, sideWidth, height);
                right = sideLeft - Theme.SplitterThickness;
            }

            _grid.Visible = true;
            _grid.Bounds = new Rectangle(left, top, Math.Max(0, right - left), height);
        }

        /// <summary>
        /// La caja de ruta ocupa el hueco que dejan los demas elementos. El
        /// <c>ToolStrip</c> no sabe estirar un elemento, asi que el reparto se hace
        /// aqui, midiendo lo que ocupan los otros.
        /// </summary>
        private void LayoutToolbar()
        {
            int used = 0;
            foreach (ToolStripItem item in _toolbar.Items)
            {
                if (ReferenceEquals(item, _pathBox)) continue;
                used += item.GetPreferredSize(Size.Empty).Width + item.Margin.Horizontal;
            }

            int available = _toolbar.Width - used - _toolbar.Padding.Horizontal
                          - _pathBox.Margin.Horizontal - Theme.Px(8);

            _pathBox.Size = new Size(Clamp(available, Theme.Px(160), Theme.Px(1200)), Theme.Px(22));
        }

        /// <summary>
        /// <c>WM_DPICHANGED</c> se atiende aqui y no con los eventos de WinForms
        /// porque estos solo se levantan para controles hijos, y en 4.8 ademas
        /// dependen de un interruptor de <c>app.config</c> que este ejecutable no
        /// lleva —precisamente para poder ser un fichero suelto—.
        ///
        /// El rectangulo sugerido por Windows es el que conserva el tamano fisico de
        /// la ventana al pasar a un monitor de otra densidad; ignorarlo es lo que
        /// hace que una ventana "salte" de tamano al arrastrarla entre pantallas.
        /// </summary>
        protected override void WndProc(ref Message message)
        {
            if (message.Msg == Native.WmDpiChanged &&
                Native.TryReadDpiChanged(message.WParam, message.LParam,
                                         out int dpi, out Native.NativeRect suggested))
            {
                ApplyDpi(dpi);
                SetBounds(suggested.Left, suggested.Top, suggested.Width, suggested.Height);
                message.Result = IntPtr.Zero;
                return;
            }

            base.WndProc(ref message);
        }

        /// <summary>Rehace tipografia y metricas: con PerMonitorV2 no escala nadie por nosotros.</summary>
        private void ApplyDpi(int dpi)
        {
            Theme.SetDpi(dpi);

            Font = Theme.UiFont;
            _toolbar.Font = Theme.UiFont;
            _toolbar.Padding = new Padding(Theme.Px(6), 0, Theme.Px(6), 0);
            _toolbar.ImageScalingSize = new Size(Theme.Px(16), Theme.Px(16));
            _pathBox.Font = Theme.UiFont;
            _tree.ItemHeight = Theme.Px(20);
            _zoomSlider.Size = new Size(Theme.Px(110), Theme.Px(22));
            _zoomHost.Size = _zoomSlider.Size;
            MinimumSize = new Size(Theme.Px(820), Theme.Px(520));
            UpdateRefreshIcon();
            UpdateThemeIcon();

            ArrangeChildren();
            Invalidate(true);
        }

        private static int Clamp(int value, int minimum, int maximum)
            => value < minimum ? minimum : (value > maximum ? maximum : value);

        // ================================================================ barra de estado

        /// <summary>Barra de estado pintada a mano: dos textos y una linea.</summary>
        private sealed class StatusBarView : Control
        {
            public StatusBarView()
            {
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                         ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                TabStop = false;
            }

            public string LeftText { get; set; } = string.Empty;
            public string RightText { get; set; } = string.Empty;

            protected override void OnPaint(PaintEventArgs e)
            {
                using (var background = new SolidBrush(Theme.ToolbarBackground))
                    e.Graphics.FillRectangle(background, ClientRectangle);

                using (var pen = new Pen(Theme.Separator))
                    e.Graphics.DrawLine(pen, 0, 0, Width, 0);

                int padding = Theme.Px(10);
                var bounds = new Rectangle(padding, 0, Width - padding * 2, Height);

                TextRenderer.DrawText(e.Graphics, LeftText, Theme.SmallFont, bounds, Theme.TextDim,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);

                TextRenderer.DrawText(e.Graphics, RightText, Theme.SmallFont, bounds, Theme.TextFaint,
                    TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
            }
        }
    }
}
