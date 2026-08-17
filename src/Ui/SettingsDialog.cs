using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Imaging;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Ajustes: editores externos y caches.
    ///
    /// Se trabaja sobre una copia de la lista de editores y solo se vuelca sobre los
    /// ajustes reales al aceptar, de modo que Cancelar cancela de verdad.
    /// </summary>
    internal sealed class SettingsDialog : Form
    {
        private readonly Settings _settings;
        private readonly ThumbnailStore _store;
        private readonly List<ExternalEditor> _editors = new List<ExternalEditor>();

        private readonly ListBox _list = new ListBox();
        private readonly TextBox _name = new TextBox();
        private readonly TextBox _path = new TextBox();
        private readonly TextBox _arguments = new TextBox();
        private readonly CheckBox _colorManage = new CheckBox();
        private readonly ComboBox _labelNaming = new ComboBox();
        private readonly NumericUpDown _memoryBudget = new NumericUpDown();
        private readonly Label _cacheSize = new Label();

        private int _defaultIndex;
        private bool _updating;

        public SettingsDialog(Settings settings, ThumbnailStore store)
        {
            _settings = settings;
            _store = store;

            foreach (ExternalEditor editor in settings.Editors) _editors.Add(editor.Clone());
            _defaultIndex = settings.DefaultEditorIndex;

            BuildLayout();
            RefreshList();
            LoadGeneralSettings();
        }

        // ================================================================ construccion

        private void BuildLayout()
        {
            Text = "Ajustes de SilverSurfer";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.WindowBackground;
            ForeColor = Theme.Text;
            Font = Theme.UiFont;
            ClientSize = new Size(Theme.Px(620), Theme.Px(640));

            int margin = Theme.Px(14);
            int width = ClientSize.Width - margin * 2;
            int y = margin;

            Controls.Add(SectionLabel("Aplicaciones externas", margin, ref y, width));

            Controls.Add(Hint("Selecciona uno o varios archivos y envíalos con «Enviar a». " +
                              "Photoshop abre los RAW en Camera Raw automáticamente.",
                              margin, ref y, width));

            _list.SetBounds(margin, y, width, Theme.Px(120));
            _list.BackColor = Theme.InputBackground;
            _list.ForeColor = Theme.Text;
            _list.BorderStyle = BorderStyle.FixedSingle;
            _list.DrawMode = DrawMode.OwnerDrawFixed;
            _list.ItemHeight = Theme.Px(20);
            _list.IntegralHeight = false;
            _list.DrawItem += OnDrawListItem;
            _list.SelectedIndexChanged += (s, e) => LoadSelectedEditor();
            Controls.Add(_list);
            y += _list.Height + Theme.Px(6);

            int buttonWidth = Theme.Px(96);
            int gap = Theme.Px(6);
            int x = margin;
            Controls.Add(Button("Detectar", x, y, buttonWidth, OnDetect)); x += buttonWidth + gap;
            Controls.Add(Button("Añadir", x, y, buttonWidth, OnAdd)); x += buttonWidth + gap;
            Controls.Add(Button("Quitar", x, y, buttonWidth, OnRemove)); x += buttonWidth + gap;
            Controls.Add(Button("Subir", x, y, buttonWidth, () => MoveEditor(-1))); x += buttonWidth + gap;
            Controls.Add(Button("Predeterminado", x, y, Theme.Px(120), OnSetDefault));
            y += Theme.Px(28) + Theme.Px(10);

            Controls.Add(FieldLabel("Nombre", margin, y, Theme.Px(90)));
            _name.SetBounds(margin + Theme.Px(96), y, width - Theme.Px(96), Theme.Px(22));
            StyleInput(_name);
            _name.TextChanged += (s, e) => UpdateSelected(editor => editor.Name = _name.Text);
            Controls.Add(_name);
            y += Theme.Px(30);

            Controls.Add(FieldLabel("Ejecutable", margin, y, Theme.Px(90)));
            _path.SetBounds(margin + Theme.Px(96), y, width - Theme.Px(96) - Theme.Px(90), Theme.Px(22));
            StyleInput(_path);
            _path.TextChanged += (s, e) => UpdateSelected(editor => editor.ExecutablePath = _path.Text);
            Controls.Add(_path);
            Controls.Add(Button("Examinar…", margin + width - Theme.Px(84), y, Theme.Px(84), OnBrowse));
            y += Theme.Px(30);

            Controls.Add(FieldLabel("Argumentos", margin, y, Theme.Px(90)));
            _arguments.SetBounds(margin + Theme.Px(96), y, width - Theme.Px(96), Theme.Px(22));
            StyleInput(_arguments);
            _arguments.TextChanged += (s, e) => UpdateSelected(editor => editor.ArgumentTemplate = _arguments.Text);
            Controls.Add(_arguments);
            y += Theme.Px(26);

            Controls.Add(Hint("Vacío = se añaden las rutas al final. {files} coloca la lista donde quieras; " +
                              "{file} lanza la aplicación una vez por archivo.",
                              margin + Theme.Px(96), ref y, width - Theme.Px(96)));
            y += Theme.Px(10);

            Controls.Add(SectionLabel("Etiquetas de color", margin, ref y, width));

            Controls.Add(FieldLabel("Guardar como", margin, y, Theme.Px(90)));
            _labelNaming.SetBounds(margin + Theme.Px(96), y, width - Theme.Px(96), Theme.Px(22));
            _labelNaming.DropDownStyle = ComboBoxStyle.DropDownList;
            _labelNaming.FlatStyle = FlatStyle.Flat;
            _labelNaming.BackColor = Theme.InputBackground;
            _labelNaming.ForeColor = Theme.Text;
            foreach (LabelNaming naming in Enum.GetValues(typeof(LabelNaming)))
                _labelNaming.Items.Add(ColorLabels.DescribeNaming(naming));
            Controls.Add(_labelNaming);
            y += Theme.Px(26);

            Controls.Add(Hint("xmp:Label guarda texto, no un color, y cada programa lo traduce con su propia " +
                              "tabla. Las estrellas (xmp:Rating) son estándar y las lee todo el mundo.",
                              margin + Theme.Px(96), ref y, width - Theme.Px(96)));
            y += Theme.Px(6);

            Controls.Add(SectionLabel("Rendimiento", margin, ref y, width));

            _colorManage.SetBounds(margin, y, width, Theme.Px(22));
            _colorManage.Text = "Gestionar color en la vista previa grande (más fiel, unos ms más lento)";
            _colorManage.ForeColor = Theme.Text;
            _colorManage.FlatStyle = FlatStyle.Flat;
            Controls.Add(_colorManage);
            y += Theme.Px(28);

            Controls.Add(FieldLabel("Caché en RAM", margin, y, Theme.Px(110)));
            _memoryBudget.SetBounds(margin + Theme.Px(116), y, Theme.Px(80), Theme.Px(22));
            _memoryBudget.Minimum = 48;
            _memoryBudget.Maximum = 2048;
            _memoryBudget.Increment = 16;
            _memoryBudget.BackColor = Theme.InputBackground;
            _memoryBudget.ForeColor = Theme.Text;
            _memoryBudget.BorderStyle = BorderStyle.FixedSingle;
            Controls.Add(_memoryBudget);
            Controls.Add(FieldLabel("MB", margin + Theme.Px(202), y, Theme.Px(40)));
            y += Theme.Px(30);

            _cacheSize.SetBounds(margin, y, width - Theme.Px(130), Theme.Px(22));
            _cacheSize.ForeColor = Theme.TextDim;
            _cacheSize.TextAlign = ContentAlignment.MiddleLeft;
            Controls.Add(_cacheSize);
            Controls.Add(Button("Vaciar caché", margin + width - Theme.Px(120), y, Theme.Px(120), OnClearCache));
            y += Theme.Px(36);

            var accept = Button("Aceptar", ClientSize.Width - margin - Theme.Px(200), ClientSize.Height - margin - Theme.Px(28), Theme.Px(96), OnAccept);
            var cancel = Button("Cancelar", ClientSize.Width - margin - Theme.Px(96), ClientSize.Height - margin - Theme.Px(28), Theme.Px(96), () => { DialogResult = DialogResult.Cancel; Close(); });
            Controls.Add(accept);
            Controls.Add(cancel);
            AcceptButton = accept;
            CancelButton = cancel;
        }

        private Label SectionLabel(string text, int x, ref int y, int width)
        {
            var label = new Label
            {
                Text = text.ToUpperInvariant(),
                Font = Theme.SmallFontBold,
                ForeColor = Theme.Accent,
                AutoSize = false
            };
            label.SetBounds(x, y, width, Theme.Px(20));
            y += Theme.Px(24);
            return label;
        }

        private Label Hint(string text, int x, ref int y, int width)
        {
            int height = Theme.Px(32);
            var label = new Label
            {
                Text = text,
                Font = Theme.SmallFont,
                ForeColor = Theme.TextFaint,
                AutoSize = false
            };
            label.SetBounds(x, y, width, height);
            y += height;
            return label;
        }

        private static Label FieldLabel(string text, int x, int y, int width)
        {
            var label = new Label
            {
                Text = text,
                ForeColor = Theme.TextDim,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false
            };
            label.SetBounds(x, y, width, Theme.Px(22));
            return label;
        }

        private static void StyleInput(TextBox box)
        {
            box.BackColor = Theme.InputBackground;
            box.ForeColor = Theme.Text;
            box.BorderStyle = BorderStyle.FixedSingle;
        }

        private static Button Button(string text, int x, int y, int width, Action action)
        {
            var button = new Button
            {
                Text = text,
                FlatStyle = FlatStyle.Flat,
                BackColor = Theme.ToolbarBackground,
                ForeColor = Theme.Text,
                UseVisualStyleBackColor = false
            };
            button.FlatAppearance.BorderColor = Theme.InputBorder;
            button.FlatAppearance.MouseOverBackColor = Theme.ButtonHover;
            button.FlatAppearance.MouseDownBackColor = Theme.ButtonPressed;
            button.SetBounds(x, y, width, Theme.Px(26));
            button.Click += (s, e) => action();
            return button;
        }

        private void OnDrawListItem(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _editors.Count) return;

            bool selected = (e.State & DrawItemState.Selected) != 0;
            using (var background = new SolidBrush(selected ? Theme.CellSelected : Theme.InputBackground))
                e.Graphics.FillRectangle(background, e.Bounds);

            ExternalEditor editor = _editors[e.Index];
            string text = editor.DisplayName;
            if (e.Index == _defaultIndex) text += "   (predeterminado)";
            if (!editor.Exists) text += "   ⚠ no encontrado";

            TextRenderer.DrawText(e.Graphics, text, Theme.UiFont,
                Rectangle.Inflate(e.Bounds, -Theme.Px(6), 0),
                editor.Exists ? Theme.Text : Theme.Warning,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis);
        }

        // ================================================================ ordenes

        private void RefreshList()
        {
            _updating = true;
            int selected = _list.SelectedIndex;

            _list.BeginUpdate();
            _list.Items.Clear();
            foreach (ExternalEditor editor in _editors) _list.Items.Add(editor.DisplayName);
            _list.EndUpdate();

            if (_editors.Count > 0)
                _list.SelectedIndex = Math.Max(0, Math.Min(_editors.Count - 1, selected));

            _updating = false;
            LoadSelectedEditor();
        }

        private ExternalEditor Selected =>
            _list.SelectedIndex >= 0 && _list.SelectedIndex < _editors.Count
                ? _editors[_list.SelectedIndex]
                : null;

        private void LoadSelectedEditor()
        {
            _updating = true;
            ExternalEditor editor = Selected;

            _name.Text = editor?.Name ?? string.Empty;
            _path.Text = editor?.ExecutablePath ?? string.Empty;
            _arguments.Text = editor?.ArgumentTemplate ?? string.Empty;

            _name.Enabled = _path.Enabled = _arguments.Enabled = editor != null;
            _updating = false;
        }

        private void UpdateSelected(Action<ExternalEditor> change)
        {
            if (_updating) return;

            ExternalEditor editor = Selected;
            if (editor == null) return;

            change(editor);
            int index = _list.SelectedIndex;
            if (index >= 0 && index < _list.Items.Count) _list.Items[index] = editor.DisplayName;
        }

        private void OnAdd()
        {
            _editors.Add(new ExternalEditor("Nueva aplicación", string.Empty, string.Empty));
            RefreshList();
            _list.SelectedIndex = _editors.Count - 1;
            _name.Focus();
        }

        /// <summary>Busca aplicaciones instaladas y anade las que falten.</summary>
        private void OnDetect()
        {
            List<ExternalEditor> found = EditorDiscovery.FindInstalledEditors();
            int added = 0;

            foreach (ExternalEditor candidate in found)
            {
                bool known = false;
                foreach (ExternalEditor existing in _editors)
                {
                    if (!string.Equals(existing.ExecutablePath, candidate.ExecutablePath,
                                       StringComparison.OrdinalIgnoreCase)) continue;
                    known = true;
                    break;
                }
                if (known) continue;

                _editors.Add(candidate);
                added++;
            }

            RefreshList();
            MessageBox.Show(this,
                added == 0 ? "No se ha encontrado ninguna aplicación nueva." : $"Se han añadido {added}.",
                "Detectar aplicaciones", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private void OnRemove()
        {
            int index = _list.SelectedIndex;
            if (index < 0 || index >= _editors.Count) return;

            _editors.RemoveAt(index);
            if (_defaultIndex >= _editors.Count) _defaultIndex = Math.Max(0, _editors.Count - 1);
            RefreshList();
        }

        private void MoveEditor(int delta)
        {
            int index = _list.SelectedIndex;
            int target = index + delta;
            if (index < 0 || target < 0 || target >= _editors.Count) return;

            ExternalEditor editor = _editors[index];
            _editors.RemoveAt(index);
            _editors.Insert(target, editor);

            if (_defaultIndex == index) _defaultIndex = target;
            else if (_defaultIndex == target) _defaultIndex = index;

            RefreshList();
            _list.SelectedIndex = target;
        }

        private void OnSetDefault()
        {
            if (_list.SelectedIndex < 0) return;
            _defaultIndex = _list.SelectedIndex;
            _list.Invalidate();
        }

        private void OnBrowse()
        {
            if (Selected == null) return;

            using (var dialog = new OpenFileDialog())
            {
                dialog.Title = "Selecciona el ejecutable";
                dialog.Filter = "Aplicaciones (*.exe)|*.exe|Todos los archivos (*.*)|*.*";
                if (dialog.ShowDialog(this) != DialogResult.OK) return;

                _path.Text = dialog.FileName;
                if (string.IsNullOrWhiteSpace(_name.Text) || _name.Text == "Nueva aplicación")
                    _name.Text = System.IO.Path.GetFileNameWithoutExtension(dialog.FileName);
            }
        }

        private void OnClearCache()
        {
            if (MessageBox.Show(this,
                    "Se borrarán las miniaturas guardadas. Se regenerarán solas al volver a mirar las carpetas.\n\n¿Continuar?",
                    "Vaciar caché", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
                return;

            _store.Clear();
            UpdateCacheSize();
        }

        private void LoadGeneralSettings()
        {
            _colorManage.Checked = _settings.ColorManagePreview;
            _labelNaming.SelectedIndex = (int)_settings.LabelNaming;
            _memoryBudget.Value = Math.Max(_memoryBudget.Minimum,
                                  Math.Min(_memoryBudget.Maximum, _settings.MemoryBudgetMB));
            UpdateCacheSize();
        }

        private void UpdateCacheSize()
        {
            long bytes = _store.ComputeSizeBytes();
            _cacheSize.Text = $"Caché en disco: {Model.MediaItem.FormatSize(bytes)}";
        }

        private void OnAccept()
        {
            _settings.Editors.Clear();
            foreach (ExternalEditor editor in _editors)
            {
                if (string.IsNullOrWhiteSpace(editor.ExecutablePath)) continue;
                _settings.Editors.Add(editor);
            }

            _settings.DefaultEditorIndex = Math.Max(0, Math.Min(_settings.Editors.Count - 1, _defaultIndex));
            _settings.ColorManagePreview = _colorManage.Checked;
            _settings.MemoryBudgetMB = (int)_memoryBudget.Value;
            if (_labelNaming.SelectedIndex >= 0) _settings.LabelNaming = (LabelNaming)_labelNaming.SelectedIndex;

            DialogResult = DialogResult.OK;
            Close();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.ApplyDarkTitleBar(Handle);
        }
    }
}
