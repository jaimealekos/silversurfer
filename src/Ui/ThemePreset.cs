using System.Drawing;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Un diseño completo: paleta, tipografía, densidad y tratamiento de la celda.
    ///
    /// Está separado del resto de la interfaz porque el aspecto de un visor de fotos
    /// no es decoración: el fondo condiciona cómo se percibe el color de la imagen
    /// que hay encima, y la densidad decide cuántas fotos se abarcan de un vistazo.
    /// Son decisiones de trabajo, y merecen poder compararse una al lado de otra.
    /// </summary>
    internal sealed class ThemePreset
    {
        public string Name { get; private set; }
        public string Description { get; private set; }

        // ---------------------------------------------------------------- superficies
        public Color WindowBackground;
        public Color PanelBackground;
        public Color ToolbarBackground;
        public Color GridBackground;
        public Color PreviewBackground;

        public Color CellBackground;
        public Color CellHover;
        public Color CellSelected;
        public Color CellSelectedInactive;

        public Color Separator;
        public Color SplitterHover;

        // ---------------------------------------------------------------- texto
        public Color Text;
        public Color TextDim;
        public Color TextFaint;

        /// <summary>Texto escrito encima del color de acento: distintivos, chapas.</summary>
        public Color TextOnAccent;

        /// <summary>
        /// Texto escrito encima del relleno de selección. No es lo mismo que
        /// <see cref="TextOnAccent"/>: hay diseños en que la selección se rellena con
        /// un tono apagado y no con el acento, y confundir los dos deja el nombre de
        /// la carpeta ilegible.
        /// </summary>
        public Color SelectedText;

        public Color Accent;
        public Color AccentDim;
        public Color RawBadge;
        public Color Warning;

        public Color InputBackground;
        public Color InputBorder;
        public Color ButtonHover;
        public Color ButtonPressed;

        public Color StarFilled;
        public Color StarEmpty;

        // ---------------------------------------------------------------- forma

        /// <summary>
        /// Grosor del marco de la foto. Es el único rasgo de forma que difiere entre
        /// los dos modos, y no por gusto: sobre papel el marco es tinta —más oscuro
        /// que el fondo— y sobre negro tiene que ser más claro, o la foto se derrama.
        /// </summary>
        public float ImageBorder;
        public Color ImageBorderColor;

        /// <summary>Multiplicadores de densidad sobre las métricas base.</summary>
        public float Spacing = 1f;
        public float TextScale = 1f;
        public int CornerRadius = 3;

        public string FontFamily = "Segoe UI";
        public string LabelFontFamily = "Segoe UI";

        /// <summary>
        /// Cuál de los dos modos es. De aquí cuelga también el cromo del sistema: la
        /// barra de título, los bordes y las barras de desplazamiento nativas del
        /// árbol, que Windows pinta por su cuenta y hay que avisarle.
        /// </summary>
        public bool IsDark = true;

        // ================================================================ los dos modos

        /// <summary>
        /// <b>Hoja de contactos, en claro.</b> Papel, fotos enmarcadas y apretadas,
        /// tipo de máquina de escribir bajo cada una, y el rojo de lápiz graso para
        /// marcar. Densa: se abarcan muchas más de un vistazo.
        /// </summary>
        public static ThemePreset ContactSheetLight() => new ThemePreset
        {
            Name = "Claro",
            Description = "Papel, fotos enmarcadas y densas, marcas en rojo de lápiz graso.",

            WindowBackground = Hex(0xE8E4DC),
            PanelBackground = Hex(0xF2EFE8),
            ToolbarBackground = Hex(0xE0DCD3),
            GridBackground = Hex(0xDAD5CB),
            PreviewBackground = Hex(0xCFC9BE),

            CellBackground = Hex(0xF6F3EC),
            CellHover = Hex(0xFFFDF7),
            CellSelected = Hex(0xF6E4DE),
            CellSelectedInactive = Hex(0xEAE5DB),

            Separator = Hex(0xBDB6A9),
            SplitterHover = Hex(0xA79F90),

            Text = Hex(0x24211C),
            TextDim = Hex(0x5E584E),
            TextFaint = Hex(0x8B8478),
            TextOnAccent = Hex(0xFFFFFF),
            SelectedText = Hex(0x24211C),

            Accent = Hex(0xC0392B),
            AccentDim = Hex(0x8E2A20),
            RawBadge = Hex(0x6B6357),
            Warning = Hex(0xB35309),

            InputBackground = Hex(0xFFFDF7),
            InputBorder = Hex(0xB0A899),
            ButtonHover = Hex(0xEDE8DE),
            ButtonPressed = Hex(0xD8D2C6),

            StarFilled = Hex(0xC0392B),
            StarEmpty = Hex(0xC2BBAD),

            ImageBorder = 1.4f,
            ImageBorderColor = Hex(0x3A362E),
            Spacing = 0.72f,
            TextScale = 0.88f,
            CornerRadius = 0,
            FontFamily = "Segoe UI",
            LabelFontFamily = "Consolas",
            IsDark = false
        };

        /// <summary>
        /// <b>Hoja de contactos, en oscuro.</b> El mismo diseño con la luz apagada: no
        /// cambia ni una medida, ni el marco, ni la tipografía, ni la densidad. Sólo
        /// la paleta.
        ///
        /// Dos detalles que no son un simple «invertir». El marco de la foto en claro
        /// es tinta sobre papel, y aquí tiene que ser más claro que el fondo o la foto
        /// se derrama sobre el negro. Y el negro es cálido, no neutro: el frío que
        /// pide un visor de color choca con el rojo de lápiz graso, que es lo que
        /// identifica a este diseño y se conserva en los dos modos.
        /// </summary>
        public static ThemePreset ContactSheetDark() => new ThemePreset
        {
            Name = "Oscuro",
            Description = "El mismo diseño con la luz apagada: sólo cambia la paleta.",

            WindowBackground = Hex(0x121110),
            PanelBackground = Hex(0x171614),
            ToolbarBackground = Hex(0x100F0E),
            GridBackground = Hex(0x0D0C0B),
            PreviewBackground = Hex(0x000000),

            CellBackground = Hex(0x1A1917),
            CellHover = Hex(0x232120),
            CellSelected = Hex(0x2E1A16),
            CellSelectedInactive = Hex(0x201E1C),

            Separator = Hex(0x2A2825),
            SplitterHover = Hex(0x3A3733),

            Text = Hex(0xE8E3DA),
            TextDim = Hex(0x9A938A),
            TextFaint = Hex(0x6A645C),
            TextOnAccent = Hex(0xFFFFFF),
            SelectedText = Hex(0xF2EDE4),

            Accent = Hex(0xE2503F),
            AccentDim = Hex(0x8E2A20),
            RawBadge = Hex(0x6B6357),
            Warning = Hex(0xE08A3C),

            InputBackground = Hex(0x0D0C0B),
            InputBorder = Hex(0x3A3733),
            ButtonHover = Hex(0x232120),
            ButtonPressed = Hex(0x171614),

            StarFilled = Hex(0xE2503F),
            StarEmpty = Hex(0x4A453F),

            ImageBorder = 1.4f,
            ImageBorderColor = Hex(0x57514A),
            Spacing = 0.72f,
            TextScale = 0.88f,
            CornerRadius = 0,
            FontFamily = "Segoe UI",
            LabelFontFamily = "Consolas",
            IsDark = true
        };

        /// <summary>Los dos modos, en el orden en que los recorre el botón.</summary>
        public static ThemePreset[] All() => new[]
        {
            ContactSheetLight(), ContactSheetDark()
        };

        public const int Light = 0;
        public const int Dark = 1;

        public static ThemePreset ByIndex(int index)
        {
            ThemePreset[] all = All();
            return all[index >= 0 && index < all.Length ? index : Light];
        }

        private static Color Hex(int rgb)
            => Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);
    }
}
