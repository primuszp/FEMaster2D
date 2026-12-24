using System;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>Table of the layers of a pavement, and its load. The mesh follows from them.</summary>
    internal sealed class PavementDialog : System.Windows.Forms.Form
    {
        private const string Full = "full", None = "-", Infinite = "\u221E";

        private static readonly Pavement Example = new Pavement(new[]
        {
            new PavementLayer(150, new Material(5000, 0.35)), new PavementLayer(300, new Material(300, 0.35)), new PavementLayer(0, new Material(50, 0.4))
        }, 0.7, 150);

        private readonly DataGridView grid = Theme.Grid("Layers");
        private readonly TextBox pressure, radius, spacing, asphalt;
        private readonly ComboBox type;

        /// <summary>What was entered; valid after OK.</summary>
        public Pavement Pavement { get; private set; }

        public int AsphaltLayers { get; private set; }

        /// <param name="present">Null for a new one.</param>
        public PavementDialog(Pavement present, int asphaltLayers)
        {
            var start = present ?? Example;
            Theme.Dialog(this);
            Text = present == null ? "New pavement" : "Pavement";
            ClientSize = new Size(LogicalToDeviceUnits(720), LogicalToDeviceUnits(600));
            MinimumSize = new Size(LogicalToDeviceUnits(560), LogicalToDeviceUnits(460));
            Padding = new Padding(LogicalToDeviceUnits(12));

            foreach (string column in new[] { "Layer", "Thickness", "Young's modulus", "Poisson's ratio", "Bond to the layer above", "Friction (instead of bond)" }) grid.Columns.Add(column, column);
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.Columns[0].ReadOnly = true;
            grid.Columns[0].FillWeight = 60;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = false;
            foreach (var l in start.Layers) Insert(grid.Rows.Count, l.Thickness, l.Material);
            Number();

            var fields = ValueDialog.NewTable();
            fields.Dock = DockStyle.Top;
            type = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 150, FlatStyle = FlatStyle.Flat, BackColor = Theme.Field, ForeColor = Theme.Text, AccessibleName = "Problem type" };
            type.Items.AddRange(Enum.GetValues<ProblemTypes>().Select(t => (object)Names.Of(t)).ToArray());
            fields.Controls.Add(new Label { Text = "Problem type", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) });
            fields.Controls.Add(type);
            pressure = ValueDialog.AddField(fields, "Pressure of the load", start.Pressure);
            radius = ValueDialog.AddField(fields, "Radius of the loaded circle", start.Radius);
            var extent = fields.Controls[fields.Controls.Count - 2];
            spacing = ValueDialog.AddField(fields, "Distance of a second wheel (0 = none)", start.WheelSpacing);
            asphalt = ValueDialog.AddField(fields, "Asphalt layers, from the top", asphaltLayers);
            type.SelectedIndexChanged += (s, e) =>
            {
                spacing.Enabled = Type == ProblemTypes.Axisymmetric;
                extent.Text = radius.AccessibleName = spacing.Enabled ? "Radius of the loaded circle" : "Half width of the loaded strip";
            };
            type.SelectedIndex = (int)start.Type;

            var all = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5 };
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            for (int i = 0; i < 4; i++) all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.Controls.Add(grid);
            all.Controls.Add(CurvesDialog.Row(CurvesDialog.Tool("Add layer", AddLayer), CurvesDialog.Tool("Delete layer", DeleteLayer)));
            all.Controls.Add(fields);
            all.Controls.Add(new Label
            {
                AutoSize = true, ForeColor = Theme.Dim, Margin = new Padding(3, 8, 3, 0),
                Text = "The lowest layer goes on to infinity; a single layer is a half-space.\n"
                    + "Bond: \"full\", 0 = slides freely, or the shear stress that moves the layers by one unit of length on each other.\n"
                    + "Friction: with a coefficient here the layers can also part from each other; leave the bond at \"full\" then.\n"
                    + "Use matching units, for example mm, N and MPa."
            });
            all.Controls.Add(ValueDialog.OkCancel(this, Check));
            AcceptButton = null; // Enter belongs to the table
            Controls.Add(all);
        }

        private void Insert(int at, double thickness, Material m)
        {
            grid.Rows.Insert(at, "", Text(thickness), Text(m.YoungModulus), Text(m.PoissonRatio), m.Bond is { } bond ? Text(bond) : Full, m.Friction is { } friction ? Text(friction) : "");
            grid.Rows[at].Tag = m; // keeps what the table does not show

            static string Text(double value) => value.ToString("R", CultureInfo.CurrentCulture);
        }

        private ProblemTypes Type => (ProblemTypes)type.SelectedIndex;

        // The first layer has nothing above it, and the last one no bottom.
        private void Number()
        {
            int last = grid.Rows.Count - 1;
            for (int i = 0; i <= last; i++)
            {
                var cells = grid.Rows[i].Cells;
                cells[0].Value = i == last ? $"{i + 1} (ground)" : $"{i + 1}";
                Lock(cells[1], i == last, Infinite);
                Lock(cells[4], i == 0, None);
                Lock(cells[5], i == 0, None);
            }

            void Lock(DataGridViewCell cell, bool isLocked, string text)
            {
                if (isLocked) cell.Value = text;
                cell.ReadOnly = isLocked;
                cell.Style.ForeColor = isLocked ? Theme.Dim : Theme.Text;
            }
        }

        // Below the selected layer, with the same values.
        private void AddLayer()
        {
            grid.EndEdit();
            int from = grid.CurrentCell?.RowIndex ?? 0, at = Math.Min(from + 1, grid.Rows.Count - 1);
            var source = grid.Rows[from];
            grid.Rows.Insert(at, source.Cells.Cast<DataGridViewCell>().Select(c => c.Value).ToArray());
            var added = grid.Rows[at];
            added.Tag = source.Tag;
            if (Equals(added.Cells[1].Value, Infinite)) added.Cells[1].Value = radius.Text;
            foreach (int i in new[] { at, at + 1 })
                if (Equals(grid.Rows[i].Cells[4].Value, None)) (grid.Rows[i].Cells[4].Value, grid.Rows[i].Cells[5].Value) = (Full, "");
            Number();
            grid.CurrentCell = added.Cells[1];
        }

        private void DeleteLayer()
        {
            if (grid.Rows.Count == 1 || grid.CurrentCell == null)
            {
                System.Media.SystemSounds.Beep.Play();
                return;
            }
            grid.EndEdit();
            grid.Rows.RemoveAt(grid.CurrentCell.RowIndex);
            Number();
        }

        private bool Check()
        {
            grid.EndEdit();
            bool isValid = true;
            var layers = grid.Rows.Cast<DataGridViewRow>().Select((row, i) =>
            {
                string bond = row.Cells[4].Value?.ToString().Trim() ?? "", friction = row.Cells[5].Value?.ToString().Trim() ?? "";
                double thickness = i == grid.Rows.Count - 1 ? 0 : Read(row.Cells[1]), modulus = Read(row.Cells[2]), poisson = Read(row.Cells[3]);
                bool isFull = i == 0 || bond.Length == 0 || bond.Equals(Full, StringComparison.OrdinalIgnoreCase);
                if (isFull && i > 0) row.Cells[4].Style.ForeColor = Theme.Text;
                var material = (Material)row.Tag;
                bool opens = i > 0 && friction.Length > 0;
                return new PavementLayer(thickness, material with { YoungModulus = modulus, PoissonRatio = poisson, Bond = isFull ? null : Read(row.Cells[4]), Friction = opens ? Read(row.Cells[5]) : null, Gap = opens ? material.Gap : 0 });
            }).ToArray();
            if (!isValid)
            {
                System.Media.SystemSounds.Beep.Play();
                return false;
            }
            if (!new[] { pressure, radius, spacing, asphalt }.Where(b => b.Enabled).All(ValueDialog.Check)) return false;

            try
            {
                var entered = new Pavement(layers, ValueDialog.Parse(pressure.Text).Value, ValueDialog.Parse(radius.Text).Value, spacing.Enabled ? ValueDialog.Parse(spacing.Text).Value : 0, Type);
                double count = ValueDialog.Parse(asphalt.Text).Value;
                if (count != Math.Floor(count) || count < 1 || count > Math.Max(1, layers.Length - 1))
                    throw new InvalidOperationException("The number of asphalt layers must be at least 1 and leave the ground out.");
                entered.ApplyTo(new Model()); // finds what cannot be meshed
                (Pavement, AsphaltLayers) = (entered, (int)count);
                return true;
            }
            catch (InvalidOperationException e)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            double Read(DataGridViewCell cell)
            {
                double? value = ValueDialog.Parse(cell.Value?.ToString() ?? "");
                cell.Style.ForeColor = value == null ? Theme.Load : Theme.Text;
                isValid &= value != null;
                return value ?? 0;
            }
        }
    }
}
