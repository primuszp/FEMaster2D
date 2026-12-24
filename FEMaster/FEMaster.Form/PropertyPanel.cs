using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>
    /// Groups of the property panel in the order of the work. The grid sorts them by name; tabs come before letters and are not drawn.
    /// </summary>
    internal static class Groups
    {
        public const string First = "\t\t\t\t\t\t\t";
        public const string Problem = First + "Problem", Outline = First + "Outline", Material = "\t\t\t\t\t\tMaterial", Yielding = "\t\t\t\t\tYielding", Temperature = "\t\t\t\tTemperature",
            Weight = "\t\t\tWeight and rotation", Time = "\t\tTime", Mesh = "\tMesh", Life = "Pavement life";

        /// <summary>Closed while all values in it are 0.</summary>
        public static bool IsSpecial(string group) => group is Yielding or Temperature or Weight or Life;
    }

    /// <summary>An object that hides properties which mean nothing in the present model.</summary>
    internal interface IHidesProperties
    {
        bool IsHidden(PropertyDescriptor property);
    }

    internal sealed class ShownProperties : TypeConverter
    {
        public override bool GetPropertiesSupported(ITypeDescriptorContext context) => true;

        public override PropertyDescriptorCollection GetProperties(ITypeDescriptorContext context, object value, Attribute[] attributes)
            => new PropertyDescriptorCollection(TypeDescriptor.GetProperties(value.GetType(), attributes).Cast<PropertyDescriptor>()
                .Where(p => !(value is IHidesProperties owner && owner.IsHidden(p))).ToArray());
    }

    /// <summary>Problem types with their names for people.</summary>
    internal sealed class ProblemTypeNames : EnumConverter
    {
        public ProblemTypeNames() : base(typeof(ProblemTypes)) { }

        public override object ConvertTo(ITypeDescriptorContext context, System.Globalization.CultureInfo culture, object value, Type destination)
            => destination == typeof(string) && value is ProblemTypes type ? Names.Of(type) : base.ConvertTo(context, culture, value, destination);

        public override object ConvertFrom(ITypeDescriptorContext context, System.Globalization.CultureInfo culture, object value)
            => value is string text && Enum.GetValues<ProblemTypes>().Where(t => Names.Of(t).Equals(text.Trim(), StringComparison.OrdinalIgnoreCase)).ToArray() is { Length: 1 } found
                ? found[0] : base.ConvertFrom(context, culture, value);
    }

    /// <summary>Tells how many rows a table has instead of its type.</summary>
    internal sealed class RowCount : ArrayConverter
    {
        public override object ConvertTo(ITypeDescriptorContext context, System.Globalization.CultureInfo culture, object value, Type destination)
            => destination == typeof(string) && value is Array rows ? rows.Length switch { 0 => "None", 1 => "1 row", _ => rows.Length + " rows" } : base.ConvertTo(context, culture, value, destination);
    }

    /// <summary>A property grid with the whole help text of the selected line below it.</summary>
    internal sealed class PropertyPanel : Panel
    {
        private readonly Label title, help;
        private readonly Panel helpPanel;
        private readonly Dictionary<string, bool> chosen = new Dictionary<string, bool>(); // groups that the user opened or closed
        private Dictionary<string, bool> shown = new Dictionary<string, bool>();

        public PropertyGrid Grid { get; }

        public PropertyPanel()
        {
            Grid = new PropertyGrid { Dock = DockStyle.Fill, ToolbarVisible = false, HelpVisible = false, PropertySort = PropertySort.Categorized, CanShowVisualStyleGlyphs = false }; // the arrows of Windows are too dark to see
            Theme.Apply(Grid);
            title = new Label { Dock = DockStyle.Top, AutoSize = false, UseMnemonic = false, ForeColor = Theme.Text, Font = new Font("Segoe UI Semibold", 9) };
            help = new Label { Dock = DockStyle.Fill, UseMnemonic = false, ForeColor = Theme.Dim };
            helpPanel = new Panel { Dock = DockStyle.Bottom, BackColor = Theme.Panel, Padding = new Padding(6, 6, 4, 4) };
            helpPanel.Controls.Add(help);
            helpPanel.Controls.Add(title);
            Controls.Add(Grid);
            Controls.Add(helpPanel);
            Grid.SelectedGridItemChanged += (s, e) => ShowHelp();
            Grid.HandleCreated += (s, e) => BeginInvoke(new Action(() => { Arrange(true); ShowHelp(); }));
            SizeChanged += (s, e) => ShowHelp();
        }

        public void Show(object properties)
        {
            NoteChoices();
            bool isNew = Grid.SelectedObject?.GetType() != properties.GetType();
            Grid.SelectedObject = properties;
            if (Grid.IsHandleCreated) Arrange(isNew);
        }

        private IEnumerable<GridItem> Items()
        {
            var item = Grid.SelectedGridItem;
            while (item?.Parent != null) item = item.Parent;
            return (item?.GridItems ?? (IEnumerable)Array.Empty<GridItem>()).Cast<GridItem>().Where(i => i.GridItemType == GridItemType.Category).ToList();
        }

        private void NoteChoices()
        {
            foreach (var group in Items())
                if (shown.TryGetValue(group.Label, out bool was) && was != group.Expanded) chosen[group.Label] = group.Expanded;
        }

        private void Arrange(bool fromTop)
        {
            var groups = Items().ToList();
            shown = new Dictionary<string, bool>();
            foreach (var group in groups)
            {
                bool open = chosen.TryGetValue(group.Label, out bool wish) ? wish
                    : !Groups.IsSpecial(group.Label) || group.GridItems.Cast<GridItem>().Any(i => i.PropertyDescriptor is { IsReadOnly: false } && i.Value is double and not 0);
                if (group.Expanded != open) group.Expanded = open;
                shown[group.Label] = open;
            }
            if (fromTop && groups.FirstOrDefault()?.GridItems.Cast<GridItem>().FirstOrDefault() is { } first)
            {
                groups[0].Select(); // scrolls to the heading
                first.Select();
            }
        }

        private void ShowHelp()
        {
            var item = Grid.SelectedGridItem;
            title.Text = item?.Label?.Trim();
            help.Text = item?.PropertyDescriptor?.Description;
            int width = Math.Max(ClientSize.Width - helpPanel.Padding.Horizontal - help.Margin.Horizontal, 50);
            title.Height = title.Font.Height + 2;
            int lines = TextRenderer.MeasureText(help.Text + " ", help.Font, new Size(width, int.MaxValue), TextFormatFlags.WordBreak).Height;
            helpPanel.Height = title.Height + Math.Max(lines, 2 * help.Font.Height) + helpPanel.Padding.Vertical + 2;
        }
    }
}
