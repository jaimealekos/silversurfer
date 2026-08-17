using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Envia la seleccion a una aplicacion externa.
    ///
    /// Photoshop, al recibir un RAW por linea de ordenes, lo abre en Camera Raw sin
    /// mas ceremonia: no hace falta ningun truco de automatizacion.
    ///
    /// El unico detalle delicado es el troceado. La linea de ordenes de Windows tiene
    /// un limite practico, asi que una seleccion grande se parte en varios lotes; y al
    /// primero se le espera con <see cref="Process.WaitForInputIdle()"/>, porque si
    /// Photoshop aun no estaba arrancado, lanzar el segundo lote de inmediato abriria
    /// una <b>segunda</b> instancia en vez de enrutar a la primera.
    /// </summary>
    internal static class EditorLauncher
    {
        /// <summary>Limite conservador: el real ronda 32 767 caracteres.</summary>
        private const int MaxCommandLineChars = 30000;

        private const int FirstLaunchWaitMs = 90000;

        /// <summary>Marcador para aplicaciones que solo aceptan un fichero por invocacion.</summary>
        public const string SingleFilePlaceholder = "{file}";

        public static bool Launch(ExternalEditor editor, IList<string> files, out string error)
        {
            error = null;

            if (editor == null || string.IsNullOrEmpty(editor.ExecutablePath))
            {
                error = "No hay ningun editor configurado.";
                return false;
            }
            if (!editor.Exists)
            {
                error = $"No se encuentra el ejecutable:\n{editor.ExecutablePath}";
                return false;
            }
            if (files == null || files.Count == 0)
            {
                error = "No hay ningun archivo seleccionado.";
                return false;
            }

            try
            {
                bool oneAtATime = editor.ArgumentTemplate.IndexOf(
                    SingleFilePlaceholder, StringComparison.OrdinalIgnoreCase) >= 0;

                bool first = true;
                foreach (string arguments in BuildInvocations(editor, files, oneAtATime))
                {
                    Process process = StartProcess(editor.ExecutablePath, arguments);
                    if (first && process != null)
                    {
                        WaitUntilReady(process);
                        first = false;
                    }
                }
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("EditorLauncher.Launch", ex);
                error = $"No se ha podido iniciar {editor.DisplayName}:\n{ex.Message}";
                return false;
            }
        }

        /// <summary>
        /// Genera las lineas de argumentos, ya troceadas si hace falta.
        ///
        /// Visible para las pruebas: aqui es donde una seleccion grande se puede
        /// perder por el camino sin que nadie se entere, asi que conviene poder
        /// comprobarlo sin arrancar Photoshop.
        /// </summary>
        internal static IEnumerable<string> BuildInvocations(ExternalEditor editor, IList<string> files, bool oneAtATime)
        {
            string template = editor.ArgumentTemplate ?? string.Empty;

            if (oneAtATime)
            {
                foreach (string file in files)
                    yield return template.Replace(SingleFilePlaceholder, Quote(file));
                yield break;
            }

            // Presupuesto de caracteres disponible para las rutas en cada lote.
            int overhead = editor.ExecutablePath.Length + template.Length + 8;
            int budget = Math.Max(1024, MaxCommandLineChars - overhead);

            var batch = new StringBuilder(1024);
            foreach (string file in files)
            {
                string quoted = Quote(file);
                if (batch.Length > 0 && batch.Length + 1 + quoted.Length > budget)
                {
                    yield return Compose(template, batch.ToString());
                    batch.Length = 0;
                }
                if (batch.Length > 0) batch.Append(' ');
                batch.Append(quoted);
            }
            if (batch.Length > 0)
                yield return Compose(template, batch.ToString());
        }

        private static string Compose(string template, string quotedFiles)
        {
            if (string.IsNullOrEmpty(template)) return quotedFiles;

            int placeholder = template.IndexOf(ExternalEditor.FilesPlaceholder, StringComparison.OrdinalIgnoreCase);
            if (placeholder < 0) return template + " " + quotedFiles;

            return template.Substring(0, placeholder)
                 + quotedFiles
                 + template.Substring(placeholder + ExternalEditor.FilesPlaceholder.Length);
        }

        private static Process StartProcess(string executable, string arguments)
        {
            var info = new ProcessStartInfo(executable, arguments)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable) ?? string.Empty
            };
            return Process.Start(info);
        }

        /// <summary>
        /// Espera a que el proceso tenga bucle de mensajes. Si falla (proceso sin
        /// interfaz, permisos, ya cerrado) se continua: es una optimizacion, no un
        /// requisito.
        /// </summary>
        private static void WaitUntilReady(Process process)
        {
            try { process.WaitForInputIdle(FirstLaunchWaitMs); }
            catch (Exception) { }
        }

        // ------------------------------------------------------------- shell

        public static void OpenWithDefault(string file)
        {
            try
            {
                Process.Start(new ProcessStartInfo(file) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                Log.Error("EditorLauncher.OpenWithDefault", ex);
            }
        }

        public static void RevealInExplorer(string file)
        {
            try
            {
                if (File.Exists(file))
                    Process.Start("explorer.exe", "/select,\"" + file + "\"");
                else if (Directory.Exists(file))
                    Process.Start("explorer.exe", Quote(file));
            }
            catch (Exception ex)
            {
                Log.Error("EditorLauncher.RevealInExplorer", ex);
            }
        }

        private static string Quote(string value) => "\"" + value + "\"";
    }
}
