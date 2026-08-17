using System;
using System.IO;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Aplicacion externa a la que se puede enviar la seleccion.
    ///
    /// <see cref="ArgumentTemplate"/> admite el marcador <c>{files}</c>, que se
    /// sustituye por la lista de rutas entrecomilladas. Si esta vacia, las rutas
    /// se anaden al final — que es lo que quiere Photoshop, y basta para que abra
    /// los RAW directamente en Camera Raw.
    /// </summary>
    internal sealed class ExternalEditor
    {
        public const string FilesPlaceholder = "{files}";

        public ExternalEditor()
        {
            Name = string.Empty;
            ExecutablePath = string.Empty;
            ArgumentTemplate = string.Empty;
        }

        public ExternalEditor(string name, string executablePath, string argumentTemplate)
        {
            Name = name ?? string.Empty;
            ExecutablePath = executablePath ?? string.Empty;
            ArgumentTemplate = argumentTemplate ?? string.Empty;
        }

        public string Name { get; set; }
        public string ExecutablePath { get; set; }
        public string ArgumentTemplate { get; set; }

        /// <summary>El ejecutable existe ahora mismo en disco.</summary>
        public bool Exists
        {
            get
            {
                if (string.IsNullOrEmpty(ExecutablePath)) return false;
                try { return File.Exists(ExecutablePath); }
                catch (Exception) { return false; }
            }
        }

        public string DisplayName
        {
            get
            {
                if (!string.IsNullOrEmpty(Name)) return Name;
                if (string.IsNullOrEmpty(ExecutablePath)) return "(sin nombre)";
                try { return Path.GetFileNameWithoutExtension(ExecutablePath); }
                catch (Exception) { return ExecutablePath; }
            }
        }

        public ExternalEditor Clone() => new ExternalEditor(Name, ExecutablePath, ArgumentTemplate);
    }
}
