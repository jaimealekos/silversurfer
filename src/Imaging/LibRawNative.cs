using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using SilverSurfer.Core;

namespace SilverSurfer.Imaging
{
    /// <summary>
    /// Enlace con <c>libraw.dll</c>, la biblioteca que revela negativos digitales.
    ///
    /// Se usa <b>sólo su API en C</b>, no la estructura <c>libraw_data_t</c>. Esa
    /// estructura tiene cientos de campos y su disposición cambia entre versiones:
    /// leerla por desplazamientos sería frágil y se rompería al actualizar la
    /// biblioteca. Las funciones <c>libraw_set_*</c> y <c>libraw_get_*</c> son
    /// estables y hacen todo lo que aquí hace falta.
    ///
    /// La biblioteca es opcional: si el fichero no está junto al ejecutable, la
    /// primera llamada falla, se anota y el programa sigue funcionando con las vistas
    /// previas embebidas. El <c>.exe</c> por sí solo nunca deja de funcionar.
    /// </summary>
    internal static class LibRawNative
    {
        private const string Library = "libraw.dll";

        // ---------------------------------------------------------------- ciclo de vida

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr libraw_init(uint flags);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl, CharSet = CharSet.Unicode)]
        public static extern int libraw_open_wfile(IntPtr data, [MarshalAs(UnmanagedType.LPWStr)] string path);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int libraw_unpack(IntPtr data);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern int libraw_dcraw_process(IntPtr data);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr libraw_dcraw_make_mem_image(IntPtr data, out int error);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_dcraw_clear_mem(IntPtr image);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_close(IntPtr data);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern IntPtr libraw_version();

        // ---------------------------------------------------------------- parámetros

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_set_output_color(IntPtr data, int value);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_set_output_bps(IntPtr data, int value);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_set_no_auto_bright(IntPtr data, int value);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_set_bright(IntPtr data, float value);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_set_gamma(IntPtr data, int index, float value);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_set_user_mul(IntPtr data, int index, float value);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_set_demosaic(IntPtr data, int value);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern void libraw_set_highlight(IntPtr data, int value);

        // ---------------------------------------------------------------- consultas

        /// <summary>Matriz de 3x4 que lleva del espacio de la cámara a sRGB lineal.</summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern float libraw_get_rgb_cam(IntPtr data, int row, int column);

        /// <summary>Multiplicadores del balance de blancos con el que se disparó.</summary>
        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern float libraw_get_cam_mul(IntPtr data, int index);

        [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
        public static extern float libraw_get_pre_mul(IntPtr data, int index);

        // ---------------------------------------------------------------- salida

        /// <summary>
        /// Cabecera de la imagen revelada. Los píxeles vienen justo detrás, en
        /// memoria contigua.
        /// </summary>
        [StructLayout(LayoutKind.Sequential)]
        public struct ProcessedImage
        {
            public int Type;              // 2 = mapa de bits
            public ushort Height;
            public ushort Width;
            public ushort Colors;
            public ushort Bits;
            public uint DataSize;
        }

        public const int ImageBitmap = 2;
        public const int ColorSpaceSrgb = 1;
        public const int DemosaicLinear = 0;

        /// <summary>Tamaño de la cabecera; los píxeles empiezan a continuación.</summary>
        public static readonly int HeaderSize = Marshal.SizeOf(typeof(ProcessedImage));

        // ---------------------------------------------------------------- disponibilidad

        private static bool? _available;
        private static string _version;
        private static readonly object Sync = new object();

        /// <summary>Ruta esperada de la biblioteca: junto al ejecutable.</summary>
        public static string ExpectedPath
        {
            get
            {
                try { return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath) ?? string.Empty, Library); }
                catch (Exception) { return Library; }
            }
        }

        public static string Version
        {
            get { lock (Sync) return _version; }
        }

        /// <summary>
        /// Comprueba una sola vez si la biblioteca está y responde. Cargarla es lo
        /// que puede fallar, así que se hace dentro de un intento controlado.
        /// </summary>
        public static bool IsAvailable
        {
            get
            {
                lock (Sync)
                {
                    if (_available.HasValue) return _available.Value;

                    try
                    {
                        IntPtr text = libraw_version();
                        _version = text == IntPtr.Zero ? "?" : Marshal.PtrToStringAnsi(text);
                        _available = true;
                        Log.Warn("LibRaw disponible, versión " + _version);
                    }
                    catch (DllNotFoundException)
                    {
                        _available = false;
                        Log.Warn("libraw.dll no encontrada junto al ejecutable; revelado RAW desactivado");
                    }
                    catch (Exception ex)
                    {
                        _available = false;
                        Log.Error("LibRawNative.IsAvailable", ex);
                    }

                    return _available.Value;
                }
            }
        }
    }
}
