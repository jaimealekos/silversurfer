using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Localiza editores externos instalados. Photoshop se busca a fondo porque es
    /// el destino habitual (abrir un RAW en Photoshop lo abre en Camera Raw); el
    /// resto se resuelve por el mecanismo estandar de Windows <c>App Paths</c>.
    /// </summary>
    internal static class EditorDiscovery
    {
        private const string AppPathsKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths\";

        /// <summary>Ejecutables conocidos: nombre visible + nombre del .exe.</summary>
        private static readonly string[][] WellKnown = new string[][]
        {
            new string[] { "Capture One",       "CaptureOne.exe"  },
            new string[] { "Affinity Photo",    "Photo.exe"       },
            new string[] { "DxO PhotoLab",      "DxO.PhotoLab.exe"},
            new string[] { "RawTherapee",       "rawtherapee.exe" },
            new string[] { "darktable",         "darktable.exe"   },
            new string[] { "IrfanView",         "i_view64.exe"    },
            new string[] { "FastStone Viewer",  "FSViewer.exe"    },
            new string[] { "Paint.NET",         "paintdotnet.exe" },
            new string[] { "GIMP",              "gimp-2.10.exe"   },
        };

        // ------------------------------------------------------------- Photoshop

        /// <summary>
        /// Devuelve el Photoshop de version mas alta que encuentre, o null.
        /// </summary>
        public static ExternalEditor FindPhotoshop()
        {
            string best = null;
            double bestVersion = -1;

            ScanPhotoshopHive(RegistryView.Registry64, ref best, ref bestVersion);
            ScanPhotoshopHive(RegistryView.Registry32, ref best, ref bestVersion);
            ScanPhotoshopFolders(ref best, ref bestVersion);

            if (best == null)
            {
                string viaAppPaths = FindInAppPaths("Photoshop.exe");
                if (viaAppPaths != null) best = viaAppPaths;
            }

            if (best == null) return null;
            return new ExternalEditor(DescribePhotoshop(best), best, string.Empty);
        }

        private static void ScanPhotoshopHive(RegistryView view, ref string best, ref double bestVersion)
        {
            try
            {
                using (RegistryKey baseKey = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view))
                using (RegistryKey adobe = baseKey.OpenSubKey(@"SOFTWARE\Adobe\Photoshop"))
                {
                    if (adobe == null) return;
                    foreach (string versionName in adobe.GetSubKeyNames())
                    {
                        using (RegistryKey vk = adobe.OpenSubKey(versionName))
                        {
                            if (vk == null) continue;
                            string appPath = vk.GetValue("ApplicationPath") as string;
                            if (string.IsNullOrEmpty(appPath)) continue;

                            string exe = Path.Combine(appPath, "Photoshop.exe");
                            if (!File.Exists(exe)) continue;

                            double v;
                            if (!double.TryParse(versionName, NumberStyles.Float, CultureInfo.InvariantCulture, out v))
                                v = 0;
                            if (v > bestVersion) { bestVersion = v; best = exe; }
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Log.Error("EditorDiscovery.ScanPhotoshopHive", ex);
            }
        }

        private static void ScanPhotoshopFolders(ref string best, ref double bestVersion)
        {
            string[] roots = new string[]
            {
                Environment.GetEnvironmentVariable("ProgramFiles"),
                Environment.GetEnvironmentVariable("ProgramW6432"),
                Environment.GetEnvironmentVariable("ProgramFiles(x86)")
            };

            foreach (string root in roots)
            {
                if (string.IsNullOrEmpty(root)) continue;
                string adobeDir = Path.Combine(root, "Adobe");
                try
                {
                    if (!Directory.Exists(adobeDir)) continue;
                    foreach (string dir in Directory.GetDirectories(adobeDir, "Adobe Photoshop*"))
                    {
                        string exe = Path.Combine(dir, "Photoshop.exe");
                        if (!File.Exists(exe)) continue;

                        // "Adobe Photoshop 2025" -> 2025. Sirve solo para ordenar.
                        double v = ExtractTrailingNumber(Path.GetFileName(dir));
                        if (v > bestVersion) { bestVersion = v; best = exe; }
                    }
                }
                catch (Exception ex)
                {
                    Log.Error("EditorDiscovery.ScanPhotoshopFolders", ex);
                }
            }
        }

        private static double ExtractTrailingNumber(string text)
        {
            int i = text.Length;
            while (i > 0 && char.IsDigit(text[i - 1])) i--;
            if (i >= text.Length) return 0;
            double v;
            double.TryParse(text.Substring(i), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            return v;
        }

        private static string DescribePhotoshop(string exePath)
        {
            try
            {
                string folder = Path.GetFileName(Path.GetDirectoryName(exePath));
                if (!string.IsNullOrEmpty(folder) && folder.IndexOf("Photoshop", StringComparison.OrdinalIgnoreCase) >= 0)
                    return folder;
            }
            catch (Exception) { }
            return "Adobe Photoshop";
        }

        // ------------------------------------------------------------- genericos

        /// <summary>Resuelve un ejecutable a traves del registro <c>App Paths</c>.</summary>
        public static string FindInAppPaths(string exeName)
        {
            RegistryView[] views = new RegistryView[] { RegistryView.Registry64, RegistryView.Registry32 };
            RegistryHive[] hives = new RegistryHive[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser };

            foreach (RegistryHive hive in hives)
            {
                foreach (RegistryView view in views)
                {
                    try
                    {
                        using (RegistryKey baseKey = RegistryKey.OpenBaseKey(hive, view))
                        using (RegistryKey key = baseKey.OpenSubKey(AppPathsKey + exeName))
                        {
                            if (key == null) continue;
                            string path = key.GetValue(null) as string;
                            if (string.IsNullOrEmpty(path)) continue;
                            path = path.Trim('"');
                            if (File.Exists(path)) return path;
                        }
                    }
                    catch (Exception) { /* vista de registro no disponible */ }
                }
            }
            return null;
        }

        /// <summary>Editores conocidos que estan realmente instalados, para ofrecerlos en Ajustes.</summary>
        public static List<ExternalEditor> FindInstalledEditors()
        {
            List<ExternalEditor> found = new List<ExternalEditor>();

            ExternalEditor ps = FindPhotoshop();
            if (ps != null) found.Add(ps);

            foreach (string[] entry in WellKnown)
            {
                string path = FindInAppPaths(entry[1]);
                if (path != null) found.Add(new ExternalEditor(entry[0], path, string.Empty));
            }
            return found;
        }
    }
}
