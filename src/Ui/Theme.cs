using System;
using System.Drawing;

namespace SilverSurfer.Ui
{
    /// <summary>
    /// Paleta, tipografía y métricas en vigor.
    ///
    /// Los valores ya no están escritos aquí: vienen de un <see cref="ThemePreset"/>
    /// intercambiable. Esta clase sigue siendo el único sitio del que tira el resto
    /// de la interfaz, así que cambiar de diseño no toca ni una línea de pintado.
    ///
    /// Las métricas se dan en píxeles lógicos (a 96 ppp) y se escalan por
    /// <see cref="Px"/>: al pintar la interfaz nosotros mismos con conciencia de
    /// PerMonitorV2, Windows no escala nada y escalar es cosa nuestra. El preset
    /// añade encima un factor de densidad, que es lo que separa una hoja de contactos
    /// apretada de una mesa de luz con aire.
    /// </summary>
    internal static class Theme
    {
        private static ThemePreset _preset = ThemePreset.ContactSheetLight();

        public static ThemePreset Preset => _preset;

        /// <summary>Cambia de diseño. Hay que rehacer las fuentes después.</summary>
        public static void SetPreset(ThemePreset preset)
        {
            if (preset == null) return;
            _preset = preset;
            RebuildFonts();
        }

        // ================================================================ color

        public static Color WindowBackground => _preset.WindowBackground;
        public static Color PanelBackground => _preset.PanelBackground;
        public static Color ToolbarBackground => _preset.ToolbarBackground;
        public static Color GridBackground => _preset.GridBackground;
        public static Color PreviewBackground => _preset.PreviewBackground;

        public static Color CellBackground => _preset.CellBackground;
        public static Color CellHover => _preset.CellHover;
        public static Color CellSelected => _preset.CellSelected;
        public static Color CellSelectedInactive => _preset.CellSelectedInactive;

        public static Color Separator => _preset.Separator;
        public static Color SplitterHover => _preset.SplitterHover;

        public static Color Text => _preset.Text;
        public static Color TextDim => _preset.TextDim;
        public static Color TextFaint => _preset.TextFaint;
        public static Color TextOnAccent => _preset.TextOnAccent;
        public static Color SelectedText => _preset.SelectedText;

        public static Color Accent => _preset.Accent;
        public static Color AccentDim => _preset.AccentDim;
        public static Color RawBadge => _preset.RawBadge;
        public static Color Warning => _preset.Warning;

        public static Color InputBackground => _preset.InputBackground;
        public static Color InputBorder => _preset.InputBorder;
        public static Color ButtonHover => _preset.ButtonHover;
        public static Color ButtonPressed => _preset.ButtonPressed;

        public static Color StarFilled => _preset.StarFilled;
        public static Color StarEmpty => _preset.StarEmpty;

        // ================================================================ forma

        public static float ImageBorder => _preset.ImageBorder;
        public static Color ImageBorderColor => _preset.ImageBorderColor;
        public static bool IsDark => _preset.IsDark;

        // ================================================================ etiquetas

        private static readonly Color[] LabelPalette =
        {
            Color.Empty,
            FromHex(0x4CAF50),   // 1  verde
            FromHex(0xF2C037),   // 2  amarillo
            FromHex(0xE2503F),   // 3  rojo
            FromHex(0x2F80ED),   // 4  azul
            FromHex(0x9B51E0),   // 5  morado
            FromHex(0xFF8A3D),   // 6  naranja
            FromHex(0xD9459B),   // 7  magenta
            FromHex(0x9A9AA0),   // 8  gris
            FromHex(0x1C1C1F),   // 9  negro
            FromHex(0xEDEDED),   // 10 blanco
        };

        public static Color LabelColor(int label)
            => label >= 1 && label < LabelPalette.Length ? LabelPalette[label] : Color.Empty;

        /// <summary>
        /// El negro y el blanco necesitan contorno para verse: sobre un fondo oscuro
        /// se funde uno, y sobre uno claro, el otro.
        /// </summary>
        public static bool LabelNeedsOutline(int label) => label == 9 || label == 10;

        // ================================================================ ppp

        public static int Dpi { get; private set; } = 96;
        public static float ScaleFactor => Dpi / 96f;

        /// <summary>Convierte píxeles lógicos a físicos.</summary>
        public static int Px(int logicalPixels) => (int)Math.Round(logicalPixels * ScaleFactor);

        /// <summary>Como <see cref="Px"/>, pero además aplica la densidad del diseño.</summary>
        private static int Loose(int logicalPixels)
            => Math.Max(1, (int)Math.Round(logicalPixels * ScaleFactor * _preset.Spacing));

        public static void SetDpi(int dpi)
        {
            if (dpi < 72) dpi = 96;
            if (Dpi == dpi && UiFont != null) return;

            Dpi = dpi;
            RebuildFonts();
        }

        private static void RebuildFonts()
        {
            DisposeFonts();

            float scale = ScaleFactor * _preset.TextScale;
            string family = _preset.FontFamily;
            string label = _preset.LabelFontFamily;

            UiFont = new Font(family, 9f * scale, FontStyle.Regular, GraphicsUnit.Point);
            UiFontBold = new Font(family, 9f * scale, FontStyle.Bold, GraphicsUnit.Point);
            SmallFont = new Font(label, 8f * scale, FontStyle.Regular, GraphicsUnit.Point);
            SmallFontBold = new Font(label, 8f * scale, FontStyle.Bold, GraphicsUnit.Point);
            BadgeFont = new Font(family, 6.75f * scale, FontStyle.Bold, GraphicsUnit.Point);
            HeaderFont = new Font(family, 9.5f * scale, FontStyle.Bold, GraphicsUnit.Point);
            LargeFont = new Font(family, 12f * scale, FontStyle.Regular, GraphicsUnit.Point);
        }

        private static void DisposeFonts()
        {
            UiFont?.Dispose();
            UiFontBold?.Dispose();
            SmallFont?.Dispose();
            SmallFontBold?.Dispose();
            BadgeFont?.Dispose();
            HeaderFont?.Dispose();
            LargeFont?.Dispose();
        }

        // ================================================================ tipografía

        public static Font UiFont { get; private set; }
        public static Font UiFontBold { get; private set; }
        public static Font SmallFont { get; private set; }
        public static Font SmallFontBold { get; private set; }
        public static Font BadgeFont { get; private set; }
        public static Font HeaderFont { get; private set; }
        public static Font LargeFont { get; private set; }

        // ================================================================ métricas

        public static int ToolbarHeight => Px((int)(38 * Math.Max(1f, _preset.TextScale)));
        public static int StatusBarHeight => Px((int)(24 * Math.Max(1f, _preset.TextScale)));
        public static int PanelHeaderHeight => Px(24);

        public static int CellPadding => Loose(8);
        public static int CellGap => Loose(6);
        /// <summary>Nombre de archivo más la fila de estrellas y etiqueta.</summary>
        public static int CellLabelHeight => Px((int)(34 * _preset.TextScale));
        /// <summary>Sólo la fila de clasificación, cuando los nombres están ocultos.</summary>
        public static int CellRatingHeight => Px(15);
        public static int CellCornerRadius => Px(_preset.CornerRadius);

        public static int PanelPadding => Px(10);
        public static int RowHeight => Px((int)(19 * _preset.TextScale));
        public static int GroupSpacing => Px(11);

        public static int ScrollBarWidth => Px(14);
        /// <summary>Ancho del divisor arrastrable. Fino de ver, ancho de agarrar.</summary>
        public static int SplitterThickness => Px(5);

        // ================================================================ auxiliares

        private static Color FromHex(int rgb)
            => Color.FromArgb(255, (rgb >> 16) & 0xFF, (rgb >> 8) & 0xFF, rgb & 0xFF);

        /// <summary>Mezcla lineal entre dos colores. Para estados intermedios.</summary>
        public static Color Blend(Color from, Color to, double amount)
        {
            if (amount <= 0) return from;
            if (amount >= 1) return to;

            return Color.FromArgb(
                255,
                (int)(from.R + (to.R - from.R) * amount),
                (int)(from.G + (to.G - from.G) * amount),
                (int)(from.B + (to.B - from.B) * amount));
        }
    }
}
