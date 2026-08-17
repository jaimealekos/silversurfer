using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using SilverSurfer.Core;
using SilverSurfer.Ui;

namespace SilverSurfer
{
    /// <summary>
    /// Punto de entrada.
    ///
    /// Se hace lo minimo antes de mostrar la ventana. En particular no se toca nada
    /// de imagen: WIC vive en <c>PresentationCore</c>, y cargar ese ensamblado
    /// cuesta unos milisegundos que no hay por que pagar antes de que la ventana
    /// aparezca. Se carga solo cuando se decodifica la primera miniatura.
    /// </summary>
    internal static class Program
    {
        [STAThread]
        private static int Main(string[] args)
        {
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += OnThreadException;
            AppDomain.CurrentDomain.UnhandledException += OnDomainException;

            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            AppPaths.EnsureDirectories();

            Settings settings = Settings.Load();

            // El diseno se elige antes de crear ventanas: de el depende que las barras
            // de desplazamiento nativas nazcan ya claras u oscuras, en vez de parpadear.
            Theme.SetPreset(ThemePreset.ByIndex(ResolveTheme(args, settings)));
            Native.EnableDarkMode(Theme.IsDark);

            string startFolder = ResolveStartFolder(args, settings);

            try
            {
                var window = new MainForm(settings, startFolder);
                Application.Run(window);

                if (window.RestartRequested)
                    Relaunch(window.RestartAnchor ?? settings.LastFolder);
                return 0;
            }
            catch (Exception ex)
            {
                Report(ex, fatal: true);
                return 1;
            }
        }

        /// <summary>
        /// Vuelve a arrancar tras cambiar de diseno, en la misma carpeta. No se usa
        /// <c>Application.Restart</c> porque repite la linea de ordenes original, y con
        /// ella volveria un <c>--tema=</c> que anularia justo lo que se acaba de elegir.
        /// </summary>
        private static void Relaunch(string folder)
        {
            try
            {
                string executable = Application.ExecutablePath;
                var start = new System.Diagnostics.ProcessStartInfo(executable)
                {
                    UseShellExecute = false,
                    WorkingDirectory = Path.GetDirectoryName(executable) ?? string.Empty
                };
                if (!string.IsNullOrEmpty(folder)) start.Arguments = "\"" + folder + "\"";

                System.Diagnostics.Process.Start(start);
            }
            catch (Exception ex)
            {
                Log.Error("Program.Relaunch", ex);
            }
        }

        /// <summary>Admite abrir una carpeta —o un archivo— desde la linea de ordenes.</summary>
        private static string ResolveStartFolder(string[] args, Settings settings)
        {
            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (arg == null || arg.StartsWith("--", StringComparison.Ordinal)) continue;
                    try
                    {
                        // Un archivo se devuelve tal cual: la ventana abre su carpeta y
                        // lo deja seleccionado, que es lo que se espera al arrastrar
                        // una foto encima o al volver de un cambio de modo.
                        string argument = arg.Trim('"');
                        if (Directory.Exists(argument)) return argument;
                        if (File.Exists(argument)) return argument;
                    }
                    catch (Exception) { }
                }
            }
            return settings.LastFolder;
        }

        /// <summary>
        /// <c>--tema=N</c> impone un diseno solo para esta ejecucion, sin guardarlo.
        /// Sirve para comparar los cuatro con la misma carpeta abierta, uno al lado
        /// del otro, que es la unica forma honesta de elegir uno.
        /// </summary>
        private static int ResolveTheme(string[] args, Settings settings)
        {
            const string Flag = "--tema=";
            if (args != null)
            {
                foreach (string arg in args)
                {
                    if (arg == null || !arg.StartsWith(Flag, StringComparison.OrdinalIgnoreCase)) continue;
                    int value;
                    if (int.TryParse(arg.Substring(Flag.Length), out value)) return value;
                }
            }
            return settings.ThemeIndex;
        }

        // ---------------------------------------------------------------- errores

        private static void OnThreadException(object sender, ThreadExceptionEventArgs e)
            => Report(e.Exception, fatal: false);

        private static void OnDomainException(object sender, UnhandledExceptionEventArgs e)
            => Report(e.ExceptionObject as Exception, fatal: true);

        /// <summary>
        /// Un fallo inesperado se registra y se ensena, pero no cierra el programa si
        /// se puede evitar: perder la navegacion por un fichero raro seria peor que
        /// el propio fallo.
        /// </summary>
        private static void Report(Exception exception, bool fatal)
        {
            if (exception == null) return;
            Log.Error(fatal ? "Fatal" : "Interfaz", exception);

            try
            {
                MessageBox.Show(
                    $"{exception.Message}\n\nSe ha anotado el detalle en:\n{AppPaths.LogFile}",
                    fatal ? "SilverSurfer no puede continuar" : "Se ha producido un error",
                    MessageBoxButtons.OK,
                    fatal ? MessageBoxIcon.Error : MessageBoxIcon.Warning);
            }
            catch (Exception) { }
        }
    }
}
