using System;
using System.IO;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Ubicaciones en disco que usa la aplicacion. Un unico sitio donde se decide
    /// donde vive la configuracion y donde vive la cache: nada de rutas dispersas.
    /// </summary>
    internal static class AppPaths
    {
        public const string ProductName = "SilverSurfer";

        private static readonly string ConfigDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductName);

        private static readonly string CacheDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), ProductName);

        /// <summary>%APPDATA%\SilverSurfer</summary>
        public static string ConfigDirectory => ConfigDir;

        /// <summary>%APPDATA%\SilverSurfer\settings.ini</summary>
        public static string SettingsFile => Path.Combine(ConfigDir, "settings.ini");

        /// <summary>%APPDATA%\SilverSurfer\error.log</summary>
        public static string LogFile => Path.Combine(ConfigDir, "error.log");

        /// <summary>%LOCALAPPDATA%\SilverSurfer\thumbs — cache prescindible, por eso en Local.</summary>
        public static string ThumbnailCacheDirectory => Path.Combine(CacheDir, "thumbs");

        /// <summary>Nombre anterior del programa, para recuperar lo que dejó.</summary>
        private const string LegacyProductName = "RawSurfer";

        /// <summary>Crea las carpetas si faltan. Silencioso: sin ellas la aplicacion sigue funcionando.</summary>
        public static void EnsureDirectories()
        {
            MigrateFromLegacyName();
            TryCreate(ConfigDir);
            TryCreate(ThumbnailCacheDirectory);
        }

        /// <summary>
        /// Recupera los ajustes y la caché de la versión anterior, que se llamaba de
        /// otra manera y por tanto guardaba en otra carpeta.
        ///
        /// Sin esto, cambiar el nombre del programa le costaría al usuario su editor
        /// configurado, su geometría de ventana y toda la caché de miniaturas — que
        /// se regenera, sí, pero tras varios minutos de trabajo. Se mueve, no se
        /// copia, y sólo si el destino aún no existe.
        /// </summary>
        private static void MigrateFromLegacyName()
        {
            TryMove(Path.Combine(Path.GetDirectoryName(ConfigDir) ?? string.Empty, LegacyProductName), ConfigDir);
            TryMove(Path.Combine(Path.GetDirectoryName(CacheDir) ?? string.Empty, LegacyProductName), CacheDir);
        }

        private static void TryMove(string from, string to)
        {
            try
            {
                if (string.IsNullOrEmpty(from) || !Directory.Exists(from)) return;
                if (Directory.Exists(to)) return;

                Directory.Move(from, to);
            }
            catch (Exception)
            {
                // Si no se puede, se empieza de cero: molesto, no grave.
            }
        }

        private static void TryCreate(string dir)
        {
            try { if (!Directory.Exists(dir)) Directory.CreateDirectory(dir); }
            catch (Exception) { /* sin permisos: se opera sin persistencia */ }
        }
    }
}
