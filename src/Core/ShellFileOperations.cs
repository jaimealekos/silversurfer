using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Copiar y mover archivos delegándolo en el shell de Windows.
    ///
    /// Con <c>File.Copy</c> serían cuatro líneas, y estaría peor: el shell trae ya
    /// resueltos la barra de progreso con su botón de cancelar, el «ya existe:
    /// ¿reemplazar, omitir o conservar los dos?», el recorrido de las subcarpetas,
    /// la elevación cuando el destino pide permisos de administrador y el deshacer
    /// que responde al Ctrl+Z del Explorador. Reimplementar todo eso son varios
    /// cientos de líneas de diálogos propios, peor resueltos y traducidos a mano.
    ///
    /// La llamada bloquea a quien la hace, pero no congela la aplicación: el shell
    /// levanta su propia ventana de progreso y bombea mensajes mientras copia. Es
    /// exactamente lo que se ve al copiar desde el Explorador.
    ///
    /// <c>SHFileOperation</c> está marcada como heredada desde Vista en favor de
    /// <c>IFileOperation</c>, que es COM y son doscientas líneas de interoperabilidad
    /// para el mismo resultado. Sigue funcionando en Windows 11 —por dentro acaba en
    /// la misma implementación— y aquí caben treinta.
    /// </summary>
    internal static class ShellFileOperations
    {
        /// <summary>Cómo ha terminado. Cancelar no es fallar: no hay nada que contar.</summary>
        public enum Result
        {
            Done,
            Cancelled,
            Failed
        }

        // FO_*: qué se hace.
        private const uint FunctionMove = 0x0001;
        private const uint FunctionCopy = 0x0002;

        // FOF_*: cómo se hace.
        private const ushort RenameOnCollision = 0x0008;
        private const ushort AllowUndo = 0x0040;
        private const ushort NoConfirmMakeDirectory = 0x0200;

        private const int ErrorCancelled = 1223;      // el usuario cerró el diálogo
        private const int OperationCancelled = 0x75;  // DE_OPCANCELLED

        /// <summary>
        /// Copia dentro de la carpeta indicada.
        ///
        /// <paramref name="renameOnCollision"/> se activa al pegar en la misma carpeta
        /// de la que se copió: ahí «ya existe» no es un conflicto que consultar sino la
        /// intención misma —duplicar—, y el shell numera las copias él solo.
        /// </summary>
        public static Result CopyInto(IntPtr owner, IList<string> sources, string targetDirectory,
                                      bool renameOnCollision, out string error)
        {
            ushort flags = AllowUndo | NoConfirmMakeDirectory;
            if (renameOnCollision) flags |= RenameOnCollision;

            return Run(owner, FunctionCopy, sources, targetDirectory, flags, out error);
        }

        /// <summary>Mueve dentro de la carpeta indicada.</summary>
        public static Result MoveInto(IntPtr owner, IList<string> sources, string targetDirectory,
                                      out string error)
            => Run(owner, FunctionMove, sources, targetDirectory,
                   AllowUndo | NoConfirmMakeDirectory, out error);

        private static Result Run(IntPtr owner, uint function, IList<string> sources,
                                  string targetDirectory, ushort flags, out string error)
        {
            error = null;
            if (sources == null || sources.Count == 0) return Result.Done;

            if (string.IsNullOrEmpty(targetDirectory))
            {
                error = "No hay carpeta de destino.";
                return Result.Failed;
            }

            var operation = new FileOperation
            {
                Window = owner,
                Function = function,
                From = PackPaths(sources),
                To = PackPaths(new[] { targetDirectory }),
                Flags = flags
            };

            int code;
            try
            {
                code = SHFileOperation(ref operation);
            }
            catch (Exception ex)
            {
                Log.Error("ShellFileOperations.Run", ex);
                error = ex.Message;
                return Result.Failed;
            }

            if (operation.AnyOperationsAborted || code == ErrorCancelled || code == OperationCancelled)
                return Result.Cancelled;

            if (code == 0) return Result.Done;

            error = Describe(code);
            Log.Warn("ShellFileOperations.Run :: SHFileOperation 0x" + code.ToString("X") + " (" + error + ")");
            return Result.Failed;
        }

        /// <summary>
        /// La lista de rutas tal como la espera el shell: separadas por un cero y
        /// rematada por otro. Se construye a mano porque una cadena de .NET admite
        /// ceros dentro, pero ninguna API de rutas los pone.
        /// </summary>
        internal static string PackPaths(IList<string> paths)
        {
            var packed = new StringBuilder(paths.Count * 64);
            foreach (string path in paths)
            {
                if (string.IsNullOrEmpty(path)) continue;
                packed.Append(path).Append('\0');
            }
            return packed.Append('\0').ToString();
        }

        /// <summary>
        /// Los códigos de <c>SHFileOperation</c> no son los de Windows sino los suyos,
        /// así que <c>Win32Exception</c> los traduciría mal. Se explican los que le
        /// pueden pasar a alguien que mueve fotos; el resto sale con su número, que es
        /// lo que sirve para buscarlo.
        /// </summary>
        private static string Describe(int code)
        {
            switch (code)
            {
                case 0x71: return "El origen y el destino son el mismo archivo.";
                case 0x72: return "Hay varios destinos para una sola operación.";
                case 0x73: return "El origen y el destino no están en la misma carpeta.";
                case 0x74: return "No se puede mover ni copiar la raíz de una unidad.";
                case 0x76: return "No se puede copiar una carpeta dentro de sí misma.";
                case 0x78: return "Windows ha denegado el acceso al origen.";
                case 0x79: return "La ruta resultante es demasiado larga.";
                case 0x7C: return "La ruta de origen no es válida.";
                case 0x7E: return "La ruta de destino no es válida.";
                case 0x80: return "Ya existe una carpeta con ese nombre en el destino.";
                case 0x402: return "El destino no está disponible.";
                case 0x10000: return "Se ha producido un error en la carpeta de destino.";
                default: return "Windows no ha podido completarlo (código 0x" + code.ToString("X") + ").";
            }
        }

        // ---------------------------------------------------------------- interoperabilidad

        /// <summary>
        /// <c>SHFILEOPSTRUCTW</c>. El empaquetado importa: <c>shellapi.h</c> declara la
        /// estructura con alineación natural en 64 bits y a byte en 32. Aquí sólo se
        /// compila para x64 —lo fija <c>build.ps1</c>—, así que va la de 64.
        /// </summary>
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 8)]
        private struct FileOperation
        {
            public IntPtr Window;
            public uint Function;
            public string From;
            public string To;
            public ushort Flags;
            [MarshalAs(UnmanagedType.Bool)] public bool AnyOperationsAborted;
            public IntPtr NameMappings;
            public string ProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode, EntryPoint = "SHFileOperationW")]
        private static extern int SHFileOperation(ref FileOperation operation);
    }
}
