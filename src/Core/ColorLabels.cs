using System;
using System.Collections.Generic;

namespace SilverSurfer.Core
{
    /// <summary>
    /// Cómo se escribe el nombre de la etiqueta en <c>xmp:Label</c>.
    ///
    /// Hace falta elegir porque el estándar guarda <b>texto libre</b>, no un número
    /// de color, y cada programa lo traduce con su propia tabla: un Bridge en
    /// español escribe "Aprobado" donde digiKam espera "Green".
    /// </summary>
    internal enum LabelNaming
    {
        /// <summary>Nombres de Adobe Bridge en español: Aprobado, Segundo, Seleccionar…</summary>
        BridgeSpanish = 0,
        /// <summary>Nombres de Adobe Bridge en inglés: Approved, Second, Select…</summary>
        BridgeEnglish = 1,
        /// <summary>Nombres de color en inglés: Green, Yellow, Red… Los que usan digiKam y Lightroom.</summary>
        ColorNames = 2
    }

    /// <summary>
    /// Las diez etiquetas de color, su significado y su traducción a XMP.
    ///
    /// <b>La elección de colores está condicionada por la interoperabilidad.</b>
    /// Adobe define cinco etiquetas y digiKam nueve; el conjunto de aquí es la unión
    /// de ambos —los nueve de digiKam más el morado de Adobe— de modo que ningún
    /// color es inventado y todos tienen a dónde ir.
    ///
    /// Los significados forman tres bloques con sentido de trabajo:
    /// <list type="bullet">
    /// <item><b>1–3</b> descarte rápido, el primer pase sobre la carpeta.</item>
    /// <item><b>4–7</b> estado de edición, qué le falta a la que se ha salvado.</item>
    /// <item><b>8–10</b> destino final, qué se ha hecho con ella.</item>
    /// </list>
    ///
    /// Aquí no hay colores: <c>Core</c> no conoce <c>System.Drawing</c>. La paleta
    /// vive en <c>Ui.Theme.LabelColor</c>.
    /// </summary>
    internal static class ColorLabels
    {
        public const int None = 0;
        public const int Count = 10;

        private static readonly string[] Names =
        {
            null,
            "Verde", "Amarillo", "Rojo", "Azul", "Morado",
            "Naranja", "Magenta", "Gris", "Negro", "Blanco"
        };

        private static readonly string[] Meanings =
        {
            null,
            "Seleccionada",          // 1  verde
            "Segunda opción",        // 2  amarillo
            "Descartar",             // 3  rojo
            "Pendiente de revelar",  // 4  azul
            "Revelada",              // 5  morado
            "Retoque local",         // 6  naranja
            "Recorte o reencuadre",  // 7  magenta
            "Duplicada",             // 8  gris
            "Archivada",             // 9  negro
            "Entregada"              // 10 blanco
        };

        /// <summary>Nombres de color en inglés: digiKam, Lightroom, Capture One.</summary>
        private static readonly string[] ColorNames =
        {
            null,
            "Green", "Yellow", "Red", "Blue", "Purple",
            "Orange", "Magenta", "Gray", "Black", "White"
        };

        /// <summary>
        /// Etiquetas de Adobe Bridge. Sólo cubre cinco —Adobe no define más—; del
        /// sexto en adelante se recurre al nombre de color.
        /// </summary>
        private static readonly string[] BridgeSpanish =
        {
            null,
            "Aprobado", "Segundo", "Seleccionar", "Revisar", "Tareas pendientes",
            null, null, null, null, null
        };

        private static readonly string[] BridgeEnglish =
        {
            null,
            "Approved", "Second", "Select", "Review", "To Do",
            null, null, null, null, null
        };

        /// <summary>
        /// Todo lo que aceptamos al leer, venga de donde venga. Ser generoso aquí no
        /// cuesta nada y hace que una fototeca ya etiquetada en Bridge, en Lightroom
        /// o en digiKam se encienda sola la primera vez que se abre.
        /// </summary>
        private static readonly Dictionary<string, int> Aliases =
            new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase)
            {
                { "Green", 1 }, { "Verde", 1 }, { "Aprobado", 1 }, { "Approved", 1 },
                { "Yellow", 2 }, { "Amarillo", 2 }, { "Segundo", 2 }, { "Second", 2 },
                { "Red", 3 }, { "Rojo", 3 }, { "Seleccionar", 3 }, { "Select", 3 },
                { "Blue", 4 }, { "Azul", 4 }, { "Revisar", 4 }, { "Review", 4 },
                { "Purple", 5 }, { "Morado", 5 }, { "Púrpura", 5 }, { "Violeta", 5 },
                { "Tareas pendientes", 5 }, { "To Do", 5 },
                { "Orange", 6 }, { "Naranja", 6 },
                { "Magenta", 7 }, { "Rosa", 7 }, { "Pink", 7 },
                { "Gray", 8 }, { "Grey", 8 }, { "Gris", 8 },
                { "Black", 9 }, { "Negro", 9 },
                { "White", 10 }, { "Blanco", 10 },
            };

        public static bool IsValid(int label) => label >= 1 && label <= Count;

        /// <summary>Nombre del color, para la interfaz. Siempre en español.</summary>
        public static string DisplayName(int label)
            => IsValid(label) ? Names[label] : "Sin etiqueta";

        public static string Meaning(int label)
            => IsValid(label) ? Meanings[label] : null;

        /// <summary>"Verde · Seleccionada"</summary>
        public static string Describe(int label)
            => IsValid(label) ? $"{Names[label]} · {Meanings[label]}" : "Sin etiqueta";

        /// <summary>Sólo las cinco primeras viajan a Adobe; el resto, únicamente a digiKam.</summary>
        public static bool TravelsToAdobe(int label) => label >= 1 && label <= 5;

        /// <summary>Texto que se escribirá en <c>xmp:Label</c>.</summary>
        public static string ToXmp(int label, LabelNaming naming)
        {
            if (!IsValid(label)) return string.Empty;

            switch (naming)
            {
                case LabelNaming.BridgeSpanish:
                    return BridgeSpanish[label] ?? ColorNames[label];
                case LabelNaming.BridgeEnglish:
                    return BridgeEnglish[label] ?? ColorNames[label];
                default:
                    return ColorNames[label];
            }
        }

        /// <summary>Traduce cualquier nombre conocido al índice de color.</summary>
        public static int FromXmp(string name)
        {
            if (string.IsNullOrEmpty(name)) return None;
            return Aliases.TryGetValue(name.Trim(), out int label) ? label : None;
        }

        public static string DescribeNaming(LabelNaming naming)
        {
            switch (naming)
            {
                case LabelNaming.BridgeSpanish: return "Adobe Bridge (español)";
                case LabelNaming.BridgeEnglish: return "Adobe Bridge (inglés)";
                default: return "Nombres de color (digiKam, Lightroom)";
            }
        }
    }

    /// <summary>Límites de la calificación por estrellas.</summary>
    internal static class Ratings
    {
        public const int None = 0;
        public const int Max = 5;

        public static int Clamp(int rating)
            => rating < None ? None : (rating > Max ? Max : rating);
    }
}
