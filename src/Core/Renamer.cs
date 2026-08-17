using System;
using System.IO;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Renombra archivos y carpetas.
    ///
    /// La parte que importa no es mover el archivo —eso es una línea— sino que
    /// <b>el sidecar viaje con él</b>. Un <c>.xmp</c> huérfano se lleva por delante
    /// las estrellas, las etiquetas y el revelado entero de esa foto, y el usuario no
    /// se entera hasta semanas después. Por eso el par se mueve junto o no se mueve:
    /// si el sidecar no puede seguir a su foto, se deshace el renombrado.
    /// </summary>
    internal static class Renamer
    {
        /// <summary>Comprueba que el nombre sea utilizable antes de tocar el disco.</summary>
        public static bool Validate(string name, out string error)
        {
            error = null;

            if (string.IsNullOrWhiteSpace(name))
            {
                error = "El nombre no puede estar vacío.";
                return false;
            }

            if (name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            {
                error = "El nombre no puede contener \\ / : * ? \" < > |";
                return false;
            }

            if (name.EndsWith(".", StringComparison.Ordinal) ||
                name.EndsWith(" ", StringComparison.Ordinal))
            {
                error = "El nombre no puede terminar en punto ni en espacio.";
                return false;
            }

            if (name.Length > 200)
            {
                error = "El nombre es demasiado largo.";
                return false;
            }

            return true;
        }

        // ================================================================ archivos

        /// <summary>
        /// Renombra la foto y, si lo tiene, su fichero acompañante.
        /// </summary>
        public static bool RenameFile(string path, string newName, bool isRaw,
                                      out string newPath, out string error)
        {
            newPath = path;
            if (!Validate(newName, out error)) return false;

            try
            {
                string folder = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(folder)) { error = "Ruta no válida."; return false; }

                string target = Path.Combine(folder, newName);
                if (string.Equals(target, path, StringComparison.OrdinalIgnoreCase)) return true;

                if (File.Exists(target) || Directory.Exists(target))
                {
                    error = $"Ya existe «{newName}» en esta carpeta.";
                    return false;
                }

                // Se localiza antes de mover: después, el nombre viejo ya no existe.
                string sidecar = FindSidecar(path);

                File.Move(path, target);

                if (sidecar != null && !MoveSidecar(sidecar, target, isRaw, out error))
                {
                    // El par no puede quedar separado: se deshace.
                    try { File.Move(target, path); }
                    catch (Exception rollback) { Log.Error("Renamer.Rollback", rollback); }

                    error = "No se ha podido renombrar el archivo .xmp que acompaña a la foto, " +
                            "así que no se ha renombrado nada.\n" + error;
                    return false;
                }

                newPath = target;
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Renamer.RenameFile", ex);
                error = ex.Message;
                return false;
            }
        }

        private static bool MoveSidecar(string sidecar, string newImagePath, bool isRaw, out string error)
        {
            error = null;
            try
            {
                // Se conserva la convención del sidecar existente: sustituir la
                // extensión para los negativos, añadirla para el resto.
                string target = isRaw
                    ? Path.ChangeExtension(newImagePath, ".xmp")
                    : newImagePath + ".xmp";

                if (string.Equals(sidecar, target, StringComparison.OrdinalIgnoreCase)) return true;
                if (File.Exists(target)) { error = $"Ya existe «{Path.GetFileName(target)}»."; return false; }

                File.Move(sidecar, target);
                return true;
            }
            catch (Exception ex)
            {
                Log.Error("Renamer.MoveSidecar", ex);
                error = ex.Message;
                return false;
            }
        }

        private static string FindSidecar(string imagePath)
        {
            try
            {
                string replaced = Path.ChangeExtension(imagePath, ".xmp");
                if (File.Exists(replaced)) return replaced;

                string appended = imagePath + ".xmp";
                if (File.Exists(appended)) return appended;
            }
            catch (ArgumentException) { }
            return null;
        }

        // ================================================================ carpetas

        public static bool RenameFolder(string path, string newName, out string newPath, out string error)
        {
            newPath = path;
            if (!Validate(newName, out error)) return false;

            try
            {
                string trimmed = path.TrimEnd(Path.DirectorySeparatorChar);
                string parent = Path.GetDirectoryName(trimmed);
                if (string.IsNullOrEmpty(parent))
                {
                    error = "No se puede renombrar la raíz de una unidad.";
                    return false;
                }

                string target = Path.Combine(parent, newName);
                if (string.Equals(target, trimmed, StringComparison.OrdinalIgnoreCase)) return true;

                if (Directory.Exists(target) || File.Exists(target))
                {
                    error = $"Ya existe «{newName}».";
                    return false;
                }

                Directory.Move(trimmed, target);
                newPath = target;
                return true;
            }
            catch (IOException ex)
            {
                // Lo habitual: la carpeta está abierta en otro programa.
                Log.Error("Renamer.RenameFolder", ex);
                error = "No se ha podido renombrar la carpeta. ¿La tiene abierta otro programa?\n" + ex.Message;
                return false;
            }
            catch (Exception ex)
            {
                Log.Error("Renamer.RenameFolder", ex);
                error = ex.Message;
                return false;
            }
        }
    }
}
