using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Traza minima de errores. No hay niveles, ni categorias, ni configuracion:
    /// esto solo existe para que un fallo raro deje rastro en vez de evaporarse.
    /// </summary>
    internal static class Log
    {
        private const long MaxBytes = 256 * 1024;
        private static readonly object Sync = new object();

        public static void Error(string context, Exception ex)
        {
            if (ex == null) return;
            Write("ERROR", $"{context} :: {ex.GetType().Name}: {ex.Message}");
        }

        public static void Warn(string message) => Write("WARN", message);

        private static void Write(string level, string message)
        {
            try
            {
                lock (Sync)
                {
                    string path = AppPaths.LogFile;
                    if (File.Exists(path) && new FileInfo(path).Length > MaxBytes)
                        File.WriteAllText(path, string.Empty, Encoding.UTF8);

                    string stamp = DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);
                    File.AppendAllText(path, $"{stamp} [{level}] {message}{Environment.NewLine}", Encoding.UTF8);
                }
            }
            catch (Exception)
            {
                // Si ni siquiera se puede escribir el log, no hay nada mas que hacer.
            }
        }
    }
}
