using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace FEMaster.Form
{
    /// <summary>Colors of the user interface, in one place.</summary>
    internal static class Theme
    {
        public static readonly Color Bar = Color.FromArgb(45, 48, 54);
        public static readonly Color Panel = Color.FromArgb(37, 40, 45);
        public static readonly Color Field = Color.FromArgb(52, 56, 63);
        public static readonly Color Border = Color.FromArgb(70, 75, 84);
        public static readonly Color Text = Color.FromArgb(228, 231, 236);
        public static readonly Color Dim = Color.FromArgb(158, 165, 176);
        public static readonly Color Accent = Color.FromArgb(44, 110, 180);
        public static readonly Color Hover = Color.FromArgb(66, 72, 82);

        public static readonly Color Canvas = Color.FromArgb(27, 30, 35);
        public static readonly Color MeshFill = Color.FromArgb(63, 78, 99);
        public static readonly Color MeshLine = Color.FromArgb(108, 128, 156);
        public static readonly Color Outline = Color.FromArgb(150, 205, 255);
        public static readonly Color Support = Color.FromArgb(94, 224, 160);
        public static readonly Color Load = Color.FromArgb(255, 96, 88);
        public static readonly Color Heat = Color.FromArgb(255, 170, 60);
        public static readonly Color Highlight = Color.FromArgb(255, 200, 60);

        private static readonly Color[] RegionFills =
            { Color.FromArgb(122, 92, 62), Color.FromArgb(62, 112, 86), Color.FromArgb(112, 74, 108), Color.FromArgb(112, 108, 62) };

        /// <summary>Fill of an outline with its own material.</summary>
        public static Color RegionFill(int region) => RegionFills[region % RegionFills.Length];

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void DarkTitleBar(System.Windows.Forms.Form form)
        {
            const int useImmersiveDarkMode = 20; // ignored by Windows versions that do not know it
            form.HandleCreated += (s, e) =>
            {
                int on = 1;
                DwmSetWindowAttribute(form.Handle, useImmersiveDarkMode, ref on, sizeof(int));
            };
        }

        /// <summary>Colors and buttons that all dialogs have in common.</summary>
        public static void Dialog(System.Windows.Forms.Form form)
        {
            form.Font = new Font("Segoe UI", 9);
            form.MinimizeBox = form.MaximizeBox = form.ShowInTaskbar = false;
            form.StartPosition = FormStartPosition.CenterParent;
            form.BackColor = Panel;
            form.ForeColor = Text;
            DarkTitleBar(form);
        }

        public static void Apply(PropertyGrid grid)
        {
            grid.BackColor = grid.HelpBackColor = grid.ViewBackColor = Panel;
            grid.ViewForeColor = grid.HelpForeColor = grid.CategoryForeColor = Text;
            grid.LineColor = grid.CategorySplitterColor = Bar;
            grid.ViewBorderColor = grid.HelpBorderColor = Bar;
            grid.DisabledItemForeColor = Dim;
            grid.SelectedItemWithFocusBackColor = Accent;
            grid.SelectedItemWithFocusForeColor = Color.White;
        }

        public static DataGridView Grid(string name)
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, BackgroundColor = Field, GridColor = Border, BorderStyle = BorderStyle.None, EnableHeadersVisualStyles = false,
                RowHeadersVisible = false, AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, AllowUserToResizeRows = false, AccessibleName = name,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single, ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize
            };
            grid.DefaultCellStyle.BackColor = Field;
            grid.DefaultCellStyle.ForeColor = Text;
            grid.DefaultCellStyle.SelectionBackColor = Accent;
            grid.DefaultCellStyle.SelectionForeColor = Color.White;
            grid.ColumnHeadersDefaultCellStyle.BackColor = grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = Bar;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = Text;
            return grid;
        }

        public static Button Button(string text, DialogResult result) => new Button
        {
            Text = text,
            DialogResult = result,
            AutoSize = true,
            MinimumSize = new Size(88, 30),
            FlatStyle = FlatStyle.Flat,
            BackColor = result == DialogResult.OK ? Accent : Field,
            ForeColor = Color.White
        };
    }

    internal sealed class ThemeRenderer : ToolStripProfessionalRenderer
    {
        public ThemeRenderer() : base(new Colors()) { RoundedEdges = false; }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? Theme.Text : Color.FromArgb(110, 116, 126);
            base.OnRenderItemText(e);
        }

        protected override void OnRenderArrow(ToolStripArrowRenderEventArgs e)
        {
            e.ArrowColor = Theme.Text;
            base.OnRenderArrow(e);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            if (e.ToolStrip is ToolStripDropDown) base.OnRenderToolStripBorder(e);
        }

        private sealed class Colors : ProfessionalColorTable
        {
            public override Color MenuItemSelected => Theme.Hover;
            public override Color MenuItemSelectedGradientBegin => Theme.Hover;
            public override Color MenuItemSelectedGradientEnd => Theme.Hover;
            public override Color MenuItemPressedGradientBegin => Theme.Panel;
            public override Color MenuItemPressedGradientMiddle => Theme.Panel;
            public override Color MenuItemPressedGradientEnd => Theme.Panel;
            public override Color MenuItemBorder => Theme.Border;
            public override Color MenuBorder => Theme.Border;
            public override Color MenuStripGradientBegin => Theme.Bar;
            public override Color MenuStripGradientEnd => Theme.Bar;
            public override Color StatusStripGradientBegin => Theme.Bar;
            public override Color StatusStripGradientEnd => Theme.Bar;
            public override Color ToolStripGradientBegin => Theme.Bar;
            public override Color ToolStripGradientMiddle => Theme.Bar;
            public override Color ToolStripGradientEnd => Theme.Bar;
            public override Color ToolStripBorder => Theme.Bar;
            public override Color ToolStripDropDownBackground => Theme.Panel;
            public override Color ImageMarginGradientBegin => Theme.Panel;
            public override Color ImageMarginGradientMiddle => Theme.Panel;
            public override Color ImageMarginGradientEnd => Theme.Panel;
            public override Color SeparatorDark => Theme.Border;
            public override Color SeparatorLight => Theme.Bar;
            public override Color ButtonSelectedGradientBegin => Theme.Hover;
            public override Color ButtonSelectedGradientMiddle => Theme.Hover;
            public override Color ButtonSelectedGradientEnd => Theme.Hover;
            public override Color ButtonSelectedBorder => Theme.Border;
            public override Color ButtonPressedGradientBegin => Theme.Accent;
            public override Color ButtonPressedGradientMiddle => Theme.Accent;
            public override Color ButtonPressedGradientEnd => Theme.Accent;
            public override Color ButtonCheckedGradientBegin => Theme.Accent;
            public override Color ButtonCheckedGradientMiddle => Theme.Accent;
            public override Color ButtonCheckedGradientEnd => Theme.Accent;
            public override Color CheckBackground => Theme.Accent;
            public override Color CheckSelectedBackground => Theme.Accent;
            public override Color CheckPressedBackground => Theme.Accent;
            public override Color OverflowButtonGradientBegin => Theme.Bar;
            public override Color OverflowButtonGradientMiddle => Theme.Hover;
            public override Color OverflowButtonGradientEnd => Theme.Hover;
        }
    }
}
