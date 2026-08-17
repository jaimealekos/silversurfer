using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Model;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Arbol de carpetas con carga perezosa.
    ///
    /// Cada nodo sin explorar lleva un hijo marcador para que aparezca el signo de
    /// expansion; el contenido real se lee al desplegarlo. Sin eso, abrir el
    /// programa con una unidad de veinte mil carpetas costaria varios segundos y
    /// varios cientos de megas, para mostrar diez lineas.
    ///
    /// Los iconos salen de la lista de imagenes del sistema (ver
    /// <see cref="Native.AttachSystemImageList"/>): son los del Explorador, exactos,
    /// y no cuestan memoria.
    /// </summary>
    internal sealed class FolderTreeView : TreeView
    {
        private const string PlaceholderKey = "?";

        private bool _navigating;

        public FolderTreeView()
        {
            BackColor = Theme.PanelBackground;
            ForeColor = Theme.Text;
            BorderStyle = BorderStyle.None;
            ShowLines = false;
            ShowRootLines = true;
            ShowPlusMinus = true;
            HideSelection = false;
            FullRowSelect = true;
            DrawMode = TreeViewDrawMode.OwnerDrawText;
            ItemHeight = Theme.Px(20);
        }

        /// <summary>Se dispara cuando el usuario elige una carpeta distinta.</summary>
        public event EventHandler<string> FolderChosen;

        /// <summary>Ruta de la carpeta seleccionada, o null.</summary>
        public string SelectedFolder => SelectedNode?.Tag as string;

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Native.ApplyExplorerDarkTheme(this);
            Native.AttachSystemImageList(this);
        }

        // ---------------------------------------------------------------- raices

        /// <summary>Accesos rapidos del usuario y unidades disponibles.</summary>
        public void PopulateRoots()
        {
            BeginUpdate();
            try
            {
                Nodes.Clear();

                AddSpecialFolder(Environment.SpecialFolder.Desktop, "Escritorio");
                AddSpecialFolder(Environment.SpecialFolder.MyPictures, "Imágenes");
                AddSpecialFolder(Environment.SpecialFolder.MyDocuments, "Documentos");
                AddSpecialFolder(Environment.SpecialFolder.UserProfile, "Descargas", "Downloads");

                foreach (DriveInfo drive in GetReadyDrives())
                    Nodes.Add(CreateNode(drive.RootDirectory.FullName, DescribeDrive(drive)));
            }
            finally
            {
                EndUpdate();
            }
        }

        private void AddSpecialFolder(Environment.SpecialFolder folder, string label, string subFolder = null)
        {
            try
            {
                string path = Environment.GetFolderPath(folder);
                if (string.IsNullOrEmpty(path)) return;
                if (subFolder != null) path = Path.Combine(path, subFolder);
                if (!Directory.Exists(path)) return;

                Nodes.Add(CreateNode(path, label));
            }
            catch (Exception) { }
        }

        private static IEnumerable<DriveInfo> GetReadyDrives()
        {
            DriveInfo[] drives;
            try { drives = DriveInfo.GetDrives(); }
            catch (Exception) { yield break; }

            foreach (DriveInfo drive in drives)
            {
                bool usable;
                try { usable = drive.IsReady; }
                catch (Exception) { usable = false; }
                if (usable) yield return drive;
            }
        }

        private static string DescribeDrive(DriveInfo drive)
        {
            try
            {
                string label = drive.VolumeLabel;
                string letter = drive.Name.TrimEnd('\\');
                return string.IsNullOrEmpty(label) ? letter : $"{letter}  {label}";
            }
            catch (Exception)
            {
                return drive.Name;
            }
        }

        // ---------------------------------------------------------------- nodos

        private TreeNode CreateNode(string path, string label)
        {
            int icon = Native.GetShellIconIndex(path, isDirectory: true, open: false);

            var node = new TreeNode(label)
            {
                Tag = path,
                ImageIndex = icon,
                SelectedImageIndex = icon
            };
            node.Nodes.Add(new TreeNode(PlaceholderKey));   // marcador de "sin explorar"
            return node;
        }

        private static bool IsUnexplored(TreeNode node)
            => node.Nodes.Count == 1 && node.Nodes[0].Tag == null;

        /// <summary>Sustituye el marcador por las subcarpetas reales.</summary>
        private void Populate(TreeNode node)
        {
            if (node == null || !(node.Tag is string path) || !IsUnexplored(node)) return;

            Cursor previous = Cursor.Current;
            Cursor.Current = Cursors.WaitCursor;
            BeginUpdate();
            try
            {
                node.Nodes.Clear();
                foreach (string folder in FolderModel.ListSubdirectories(path))
                    node.Nodes.Add(CreateNode(folder, Path.GetFileName(folder)));
            }
            catch (Exception ex)
            {
                Log.Error("FolderTreeView.Populate", ex);
            }
            finally
            {
                EndUpdate();
                Cursor.Current = previous;
            }
        }

        protected override void OnBeforeExpand(TreeViewCancelEventArgs e)
        {
            Populate(e.Node);
            base.OnBeforeExpand(e);
        }

        protected override void OnAfterSelect(TreeViewEventArgs e)
        {
            base.OnAfterSelect(e);
            if (_navigating) return;

            if (e.Node?.Tag is string path)
                FolderChosen?.Invoke(this, path);
        }

        // ---------------------------------------------------------------- navegacion

        /// <summary>
        /// Despliega el arbol hasta <paramref name="path"/> y lo selecciona, sin
        /// disparar <see cref="FolderChosen"/>: se usa para reflejar una navegacion
        /// que ya ha ocurrido por otra via (barra de direcciones, historial).
        /// </summary>
        public bool NavigateTo(string path)
        {
            if (string.IsNullOrEmpty(path)) return false;

            _navigating = true;
            BeginUpdate();
            try
            {
                TreeNode node = FindOrExpand(path);
                if (node == null) return false;

                SelectedNode = node;
                node.EnsureVisible();

                // EnsureVisible desplaza también en horizontal; se deshace esa parte
                // para que las carpetas raíz no queden cortadas por la izquierda.
                Native.ScrollToLeftEdge(this);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("FolderTreeView.NavigateTo", ex);
                return false;
            }
            finally
            {
                EndUpdate();
                _navigating = false;
            }
        }

        /// <summary>Baja por el arbol creando lo que haga falta hasta llegar a la ruta.</summary>
        private TreeNode FindOrExpand(string path)
        {
            string full;
            try { full = Path.GetFullPath(path).TrimEnd('\\'); }
            catch (Exception) { return null; }

            // Se busca la raiz mas especifica que sea prefijo de la ruta: asi un
            // acceso rapido como "Imágenes" gana a la unidad "C:".
            TreeNode root = null;
            int rootLength = -1;
            foreach (TreeNode candidate in Nodes)
            {
                if (!(candidate.Tag is string candidatePath)) continue;
                string trimmed = candidatePath.TrimEnd('\\');
                if (!full.StartsWith(trimmed, StringComparison.OrdinalIgnoreCase)) continue;
                if (trimmed.Length <= rootLength) continue;

                root = candidate;
                rootLength = trimmed.Length;
            }
            if (root == null) return null;

            TreeNode best = root;
            string remainder = full.Substring(rootLength).Trim('\\');
            if (remainder.Length == 0) return best;

            foreach (string segment in remainder.Split('\\'))
            {
                Populate(best);
                best.Expand();

                TreeNode child = FindChild(best.Nodes, segment);
                if (child == null) return best;
                best = child;
            }

            return best;
        }

        private static TreeNode FindChild(TreeNodeCollection nodes, string name)
        {
            foreach (TreeNode node in nodes)
            {
                if (!(node.Tag is string path)) continue;
                if (string.Equals(Path.GetFileName(path.TrimEnd('\\')), name, StringComparison.OrdinalIgnoreCase))
                    return node;
            }
            return null;
        }

        // ---------------------------------------------------------------- renombrar

        /// <summary>
        /// Se pide renombrar una carpeta. El que escucha devuelve la ruta nueva si lo
        /// consigue, o null si falla.
        /// </summary>
        public event Func<string, string, string> FolderRenameRequested;

        /// <summary>Abre el editor sobre la carpeta seleccionada.</summary>
        public void BeginRenameFolder()
        {
            TreeNode node = SelectedNode;
            if (!CanRename(node)) return;

            LabelEdit = true;
            node.BeginEdit();
        }

        /// <summary>
        /// Las raíces no se tocan: son unidades y accesos rápidos, no carpetas de
        /// verdad, y renombrarlas no significaría nada.
        /// </summary>
        private static bool CanRename(TreeNode node)
            => node != null && node.Parent != null && node.Tag is string;

        protected override void OnBeforeLabelEdit(NodeLabelEditEventArgs e)
        {
            if (!CanRename(e.Node)) e.CancelEdit = true;
            base.OnBeforeLabelEdit(e);
        }

        protected override void OnAfterLabelEdit(NodeLabelEditEventArgs e)
        {
            base.OnAfterLabelEdit(e);
            LabelEdit = false;

            // Etiqueta nula significa que el usuario canceló con Escape.
            if (e.Label == null || !(e.Node.Tag is string oldPath)) return;

            string name = e.Label.Trim();
            if (name.Length == 0 || name == e.Node.Text) { e.CancelEdit = true; return; }

            string newPath = FolderRenameRequested?.Invoke(oldPath, name);
            if (string.IsNullOrEmpty(newPath))
            {
                e.CancelEdit = true;
                return;
            }

            e.Node.Tag = newPath;

            // Las subcarpetas ya exploradas apuntan a la ruta vieja: se olvidan y se
            // vuelven a leer si hace falta. Más simple que reescribirlas una a una, y
            // sin riesgo de dejar alguna con la ruta antigua.
            e.Node.Nodes.Clear();
            e.Node.Nodes.Add(new TreeNode(PlaceholderKey));
            e.Node.Collapse();
        }

        /// <summary>Relee las subcarpetas del nodo seleccionado.</summary>
        public void RefreshSelected()
        {
            TreeNode node = SelectedNode;
            if (node == null) return;

            bool wasExpanded = node.IsExpanded;
            node.Nodes.Clear();
            node.Nodes.Add(new TreeNode(PlaceholderKey));
            if (wasExpanded) node.Expand();
        }

        // ---------------------------------------------------------------- pintado

        protected override void OnDrawNode(DrawTreeNodeEventArgs e)
        {
            bool selected = (e.State & TreeNodeStates.Selected) != 0;
            Rectangle bounds = e.Bounds;

            if (bounds.Width <= 0 || bounds.Height <= 0)
            {
                e.DrawDefault = false;
                return;
            }

            if (selected)
            {
                using (var brush = new SolidBrush(Focused ? Theme.CellSelected : Theme.CellSelectedInactive))
                    e.Graphics.FillRectangle(brush, bounds);
            }

            TextRenderer.DrawText(e.Graphics, e.Node.Text, Font, bounds,
                selected ? Theme.SelectedText : Theme.Text,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);

            e.DrawDefault = false;
        }
    }
}
