using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace SilverSurfer.Ui
{
    /// <summary>Tabla de colores del <c>ToolStrip</c> ajustada al tema oscuro.</summary>
    internal sealed class DarkColorTable : ProfessionalColorTable
    {
        public DarkColorTable() { UseSystemColors = false; }

        public override Color ToolStripGradientBegin => Theme.ToolbarBackground;
        public override Color ToolStripGradientMiddle => Theme.ToolbarBackground;
        public override Color ToolStripGradientEnd => Theme.ToolbarBackground;
        public override Color ToolStripContentPanelGradientBegin => Theme.ToolbarBackground;
        public override Color ToolStripContentPanelGradientEnd => Theme.ToolbarBackground;
        public override Color ToolStripPanelGradientBegin => Theme.ToolbarBackground;
        public override Color ToolStripPanelGradientEnd => Theme.ToolbarBackground;
        public override Color ToolStripBorder => Theme.ToolbarBackground;

        public override Color MenuStripGradientBegin => Theme.ToolbarBackground;
        public override Color MenuStripGradientEnd => Theme.ToolbarBackground;
        public override Color MenuBorder => Theme.Separator;
        public override Color MenuItemBorder => Theme.AccentDim;
        public override Color MenuItemSelected => Theme.CellSelected;
        public override Color MenuItemSelectedGradientBegin => Theme.CellSelected;
        public override Color MenuItemSelectedGradientEnd => Theme.CellSelected;
        public override Color MenuItemPressedGradientBegin => Theme.ButtonPressed;
        public override Color MenuItemPressedGradientEnd => Theme.ButtonPressed;

        public override Color ImageMarginGradientBegin => Theme.PanelBackground;
        public override Color ImageMarginGradientMiddle => Theme.PanelBackground;
        public override Color ImageMarginGradientEnd => Theme.PanelBackground;

        public override Color ButtonSelectedHighlight => Theme.ButtonHover;
        public override Color ButtonSelectedGradientBegin => Theme.ButtonHover;
        public override Color ButtonSelectedGradientMiddle => Theme.ButtonHover;
        public override Color ButtonSelectedGradientEnd => Theme.ButtonHover;
        public override Color ButtonPressedGradientBegin => Theme.ButtonPressed;
        public override Color ButtonPressedGradientMiddle => Theme.ButtonPressed;
        public override Color ButtonPressedGradientEnd => Theme.ButtonPressed;
        public override Color ButtonCheckedGradientBegin => Theme.AccentDim;
        public override Color ButtonCheckedGradientMiddle => Theme.AccentDim;
        public override Color ButtonCheckedGradientEnd => Theme.AccentDim;
        public override Color ButtonSelectedBorder => Theme.Separator;

        public override Color SeparatorDark => Theme.Separator;
        public override Color SeparatorLight => Theme.Separator;
        public override Color ToolStripDropDownBackground => Theme.PanelBackground;
    }

    /// <summary>
    /// Dibujante del <c>ToolStrip</c> y los menus contextuales.
    ///
    /// La tabla de colores no llega a todo —el texto, las flechas y el fondo de los
    /// desplegables los pinta el dibujante base con colores del sistema—, asi que
    /// hay que interceptar esos cuatro sitios. Con eso, los unicos controles nativos
    /// del programa quedan indistinguibles del resto.
    /// </summary>
    internal sealed class DarkRenderer : ToolStripProfessionalRenderer
    {
        public DarkRenderer() : base(new DarkColorTable())
        {
            RoundedEdges = false;
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            Color background = e.ToolStrip is ToolStripDropDown
                ? Theme.PanelBackground
                : Theme.ToolbarBackground;

            using (var brush = new SolidBrush(background))
                e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (!(e.ToolStrip is ToolStripDropDown)) return;

            using (var pen = new Pen(Theme.Separator))
                e.Graphics.DrawRectangle(pen, 0, 0,
                    e.ToolStrip.Width - 1, e.ToolStrip.Height - 1);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled
                ? (e.Item.Selected || e.Item.Pressed ? Theme.Text : Theme.Text)
                : Theme.TextFaint;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = e.Item.Enabled ? Theme.TextDim : Theme.TextFaint;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            Rectangle bounds = e.Item.ContentRectangle;
            using (var pen = new Pen(Theme.Separator))
            {
                if (e.Vertical)
                {
                    int x = bounds.Left + bounds.Width / 2;
                    e.Graphics.DrawLine(pen, x, bounds.Top + Theme.Px(5), x, bounds.Bottom - Theme.Px(5));
                }
                else
                {
                    int y = bounds.Top + bounds.Height / 2;
                    e.Graphics.DrawLine(pen, bounds.Left + Theme.Px(4), y, bounds.Right - Theme.Px(4), y);
                }
            }
        }

        protected override void OnRenderItemCheck(ToolStripItemImageRenderEventArgs e)
        {
            // Marca de verificacion propia: la del sistema llega con fondo claro.
            Rectangle bounds = e.ImageRectangle;
            using (var pen = new Pen(Theme.Accent, Theme.Px(2)))
            {
                var graphics = e.Graphics;
                SmoothingMode previous = graphics.SmoothingMode;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;

                int left = bounds.Left + bounds.Width / 4;
                int middle = bounds.Left + bounds.Width / 2 - Theme.Px(1);
                int right = bounds.Right - bounds.Width / 4;
                int centre = bounds.Top + bounds.Height / 2;

                graphics.DrawLines(pen, new[]
                {
                    new Point(left, centre),
                    new Point(middle, centre + bounds.Height / 5),
                    new Point(right, centre - bounds.Height / 5)
                });

                graphics.SmoothingMode = previous;
            }
        }
    }
}
