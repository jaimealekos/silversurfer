using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Interoperabilidad con Windows para las tres cosas que no se pueden hacer
    /// desde WinForms: modo oscuro en los controles nativos, barra de titulo
    /// oscura, e iconos del shell sin gastar memoria.
    ///
    /// Todo lo de aqui es opcional por diseno. Si una llamada falla —ordinales sin
    /// documentar de <c>uxtheme.dll</c>, versiones futuras de Windows— el programa
    /// sigue funcionando igual, solo que un par de detalles se ven claros. Ninguna
    /// funcionalidad depende de esto.
    /// </summary>
    internal static class Native
    {
        // ---------------------------------------------------------------- modo oscuro

        private enum PreferredAppMode
        {
            Default = 0,
            AllowDark = 1,
            ForceDark = 2,
            ForceLight = 3
        }

        [DllImport("uxtheme.dll", EntryPoint = "#135", SetLastError = true)]
        private static extern int SetPreferredAppMode(PreferredAppMode mode);

        [DllImport("uxtheme.dll", EntryPoint = "#104")]
        private static extern void RefreshImmersiveColorPolicyState();

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr window, string applicationName, string subIdList);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        private const int DwmUseImmersiveDarkMode = 20;

        private static bool _dark = true;

        /// <summary>
        /// Fija el modo claro u oscuro del proceso. Debe llamarse antes de crear
        /// ventanas para que las barras de desplazamiento nativas nazcan del color
        /// que toca en vez de parpadear.
        /// </summary>
        public static void EnableDarkMode(bool dark)
        {
            _dark = dark;
            try
            {
                SetPreferredAppMode(dark ? PreferredAppMode.ForceDark : PreferredAppMode.ForceLight);
                RefreshImmersiveColorPolicyState();
            }
            catch (Exception)
            {
                // Ordinales sin documentar: si no estan, se sigue sin ellos.
            }
        }

        /// <summary>Barra de titulo y bordes a juego (Windows 10 2004 en adelante).</summary>
        public static void ApplyDarkTitleBar(IntPtr window)
        {
            if (window == IntPtr.Zero) return;
            try
            {
                int enabled = _dark ? 1 : 0;
                DwmSetWindowAttribute(window, DwmUseImmersiveDarkMode, ref enabled, sizeof(int));
            }
            catch (Exception) { }
        }

        /// <summary>
        /// Aplica el tema del Explorador a un control nativo: afecta a las barras de
        /// desplazamiento, los signos de expansion del arbol y el resaltado al pasar
        /// el raton. Con el diseno claro se pide el tema claro, que es el normal.
        /// </summary>
        public static void ApplyExplorerDarkTheme(Control control)
        {
            if (control == null || !control.IsHandleCreated) return;
            try { SetWindowTheme(control.Handle, _dark ? "DarkMode_Explorer" : "Explorer", null); }
            catch (Exception) { }
        }

        // ---------------------------------------------------------------- iconos

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ShellFileInfo
        {
            public IntPtr Icon;
            public int IconIndex;
            public uint Attributes;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string DisplayName;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 80)] public string TypeName;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SHGetFileInfo(string path, uint fileAttributes,
            ref ShellFileInfo info, uint size, uint flags);

        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

        private const uint ShgfiIcon = 0x000000100;
        private const uint ShgfiSystemIconIndex = 0x000004000;
        private const uint ShgfiSmallIcon = 0x000000001;
        private const uint ShgfiOpenIcon = 0x000000002;
        private const uint ShgfiUseFileAttributes = 0x000000010;
        private const uint FileAttributeDirectory = 0x00000010;

        private const uint TvmSetImageList = 0x1100 + 9;
        private const uint TvmSetExtendedStyle = 0x1100 + 44;
        private const uint TvsExDoubleBuffer = 0x0004;

        /// <summary>
        /// Conecta el arbol a la <i>lista de imagenes del sistema</i>. Es un puntero
        /// compartido por todo Windows: los iconos salen exactos y el coste de
        /// memoria es cero, frente a construir un <c>ImageList</c> propio.
        ///
        /// Justamente por ser compartida, esa lista <b>no debe liberarse nunca</b>.
        /// </summary>
        public static void AttachSystemImageList(TreeView tree)
        {
            if (tree == null || !tree.IsHandleCreated) return;

            try
            {
                var info = new ShellFileInfo();
                IntPtr imageList = SHGetFileInfo(
                    "C:\\", FileAttributeDirectory, ref info, (uint)Marshal.SizeOf(info),
                    ShgfiSystemIconIndex | ShgfiSmallIcon | ShgfiUseFileAttributes);

                if (imageList != IntPtr.Zero)
                    SendMessage(tree.Handle, TvmSetImageList, IntPtr.Zero, imageList);

                SendMessage(tree.Handle, TvmSetExtendedStyle,
                            (IntPtr)TvsExDoubleBuffer, (IntPtr)TvsExDoubleBuffer);
            }
            catch (Exception) { }
        }

        /// <summary>Indice del icono de una ruta dentro de la lista de imagenes del sistema.</summary>
        public static int GetShellIconIndex(string path, bool isDirectory, bool open)
        {
            try
            {
                uint flags = ShgfiSystemIconIndex | ShgfiSmallIcon;
                if (open) flags |= ShgfiOpenIcon;

                var info = new ShellFileInfo();
                IntPtr result = SHGetFileInfo(path, isDirectory ? FileAttributeDirectory : 0,
                                              ref info, (uint)Marshal.SizeOf(info), flags);
                return result != IntPtr.Zero ? info.IconIndex : 0;
            }
            catch (Exception)
            {
                return 0;
            }
        }

        private const uint WmHScroll = 0x0114;
        private const int SbLeft = 6;

        /// <summary>
        /// Devuelve un control al margen izquierdo.
        ///
        /// Hace falta después de <c>EnsureVisible</c> en el árbol: al mostrar un nodo
        /// muy anidado, el control se desplaza también en horizontal y deja las
        /// carpetas raíz cortadas por la izquierda, que es peor que no ver el nodo.
        /// </summary>
        public static void ScrollToLeftEdge(Control control)
        {
            if (control == null || !control.IsHandleCreated) return;
            try { SendMessage(control.Handle, WmHScroll, (IntPtr)SbLeft, IntPtr.Zero); }
            catch (Exception) { }
        }

        // ---------------------------------------------------------------- ppp

        /// <summary>Windows anuncia un cambio de densidad de pantalla.</summary>
        public const int WmDpiChanged = 0x02E0;

        [StructLayout(LayoutKind.Sequential)]
        public struct NativeRect
        {
            public int Left, Top, Right, Bottom;

            public int Width => Right - Left;
            public int Height => Bottom - Top;
        }

        /// <summary>
        /// Extrae los datos de <c>WM_DPICHANGED</c>: la nueva densidad viene en la
        /// parte baja de wParam y el rectangulo sugerido en lParam. Con
        /// PerMonitorV2, respetar ese rectangulo es obligatorio: es el que mantiene
        /// la ventana del mismo tamano fisico al cruzar de monitor.
        /// </summary>
        public static bool TryReadDpiChanged(IntPtr wParam, IntPtr lParam, out int dpi, out NativeRect suggested)
        {
            dpi = 96;
            suggested = default;

            try
            {
                dpi = unchecked((short)(wParam.ToInt64() & 0xFFFF));
                if (dpi < 72) return false;
                if (lParam == IntPtr.Zero) return false;

                suggested = (NativeRect)Marshal.PtrToStructure(lParam, typeof(NativeRect));
                return suggested.Width > 0 && suggested.Height > 0;
            }
            catch (Exception)
            {
                return false;
            }
        }

        // ---------------------------------------------------------------- varios

        [DllImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetProcessDPIAware();

        /// <summary>Respaldo para el caso improbable de que el manifiesto no se aplique.</summary>
        public static void EnsureDpiAwareness()
        {
            try { SetProcessDPIAware(); }
            catch (Exception) { }
        }
    }
}
