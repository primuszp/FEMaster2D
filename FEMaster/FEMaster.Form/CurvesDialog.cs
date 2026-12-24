using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>Edits the time curves that loads and temperatures can follow.</summary>
    internal sealed class CurvesDialog : System.Windows.Forms.Form
    {
        private readonly List<(int From, TimeCurve Curve)> curves;
        private readonly ListBox list;
        private readonly TextBox name, period;
        private readonly DataGridView grid;
        private readonly Chart chart = new Chart { Dock = DockStyle.Fill };
        private readonly Control details;
        private readonly PulseDialog pulses = new PulseDialog(); // keeps its entries while this window is open
        private bool isShowing, isValid = true;

        /// <summary>Returns the curves with the index of the old one each comes from, or null if the user cancelled.</summary>
        public static List<(int From, TimeCurve Curve)> Ask(IWin32Window owner, TimeCurve[] curves, bool addOne)
        {
            using (var dialog = new CurvesDialog(curves))
            {
                if (addOne || curves.Length == 0) dialog.AddCurve();
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.curves : null;
            }
        }

        private CurvesDialog(TimeCurve[] present)
        {
            curves = present.Select((c, i) => (i, c)).ToList();
            Theme.Dialog(this);
            Disposed += (s, e) => pulses.Dispose();
            Text = "Time curves";
            ClientSize = new Size(LogicalToDeviceUnits(880), LogicalToDeviceUnits(500));
            MinimumSize = new Size(LogicalToDeviceUnits(860), LogicalToDeviceUnits(420));
            Padding = new Padding(LogicalToDeviceUnits(12));

            list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, BorderStyle = BorderStyle.None, BackColor = Theme.Field, ForeColor = Theme.Text, AccessibleName = "Curves" };
            Theme.DarkScrollBars(list);
            list.SelectedIndexChanged += (s, e) => { if (!isShowing) ShowCurve(); };
            var side = Column(list, Row(Tool("Add", AddCurve), Tool("Delete", DeleteCurve)));

            var fields = ValueDialog.NewTable();
            fields.Dock = DockStyle.Top;
            name = ValueDialog.AddField(fields, "Name", 0);
            period = ValueDialog.AddField(fields, "Repeats after (0 = never)", 0);
            name.TextChanged += (s, e) => ReadCurve();
            period.TextChanged += (s, e) => ReadCurve();

            grid = Theme.Grid("Points of the curve");
            grid.Columns.Add("time", "Time");
            grid.Columns.Add("factor", "Factor");
            foreach (DataGridViewColumn c in grid.Columns) c.SortMode = DataGridViewColumnSortMode.NotSortable;
            grid.CellValueChanged += (s, e) => ReadCurve();
            grid.UserDeletedRow += (s, e) => ReadCurve();
            grid.KeyDown += (s, e) =>
            {
                if (e.KeyData != (Keys.Control | Keys.V)) return;
                Paste(Clipboard.GetText());
                e.Handled = true;
            };

            var shapes = Row(Tool("Ramp", () => SetShape(p => new[] { (0, 0), (p, 1.0) })),
                Tool("Pulses...", MakePulses),
                Tool("On / off", () => SetShape(p => new[] { (0, 1), (p / 2, 1), (p / 2, 0.0) })),
                Tool("Sine", () => SetShape(p => TimeCurve.Sine("", p).Points)),
                Tool("From file...", LoadFile));
            var middle = Column(grid, shapes);
            details = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
            var table = (TableLayoutPanel)details;
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            table.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            table.Controls.Add(fields, 0, 0);
            table.SetColumnSpan(fields, 2);
            table.Controls.Add(middle, 0, 1);
            table.Controls.Add(chart, 1, 1);

            var all = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 24));
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 76));
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.Controls.Add(side, 0, 0);
            all.Controls.Add(details, 1, 0);
            var help = new Label
            {
                AutoSize = true, ForeColor = Theme.Dim, Margin = new Padding(3, 8, 3, 0),
                Text = "A load is multiplied by the factor. For a temperature, 0 is the one at the start and 1 the given one.\n"
                    + "Two rows with the same time make a jump. Rows can be pasted from a spreadsheet, or read from a file with a time and a factor in each row."
            };
            all.Controls.Add(help, 0, 1);
            all.SetColumnSpan(help, 2);
            var buttons = ValueDialog.OkCancel(this, Check);
            all.Controls.Add(buttons, 0, 2);
            all.SetColumnSpan(buttons, 2);
            AcceptButton = null; // Enter belongs to the table
            Controls.Add(all);

            list.Items.AddRange(curves.Select(c => (object)c.Curve.Name).ToArray());
            if (curves.Count > 0) list.SelectedIndex = 0;
            ShowCurve();
        }

        private static TableLayoutPanel Column(Control main, Control below)
        {
            var column = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            column.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            column.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            column.Controls.Add(main);
            column.Controls.Add(below);
            return column;
        }

        internal static FlowLayoutPanel Row(params Control[] controls)
        {
            var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            row.Controls.AddRange(controls);
            return row;
        }

        internal static Button Tool(string text, Action run)
        {
            var button = Theme.Button(text, DialogResult.None);
            button.MinimumSize = Size.Empty;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.Click += (s, e) => run();
            return button;
        }

        private void AddCurve()
        {
            int number = curves.Count + 1;
            while (curves.Any(c => c.Curve.Name == "Curve " + number)) number++;
            curves.Add((-1, new TimeCurve("Curve " + number, 0, new[] { (0.0, 0.0), (1.0, 1.0) })));
            list.Items.Add(curves[^1].Curve.Name);
            list.SelectedIndex = curves.Count - 1;
        }

        private void DeleteCurve()
        {
            int i = list.SelectedIndex;
            if (i < 0) return;
            curves.RemoveAt(i);
            list.Items.RemoveAt(i);
            list.SelectedIndex = Math.Min(i, curves.Count - 1);
            ShowCurve();
        }

        // The shapes fill the time after which the curve repeats, or one unit.
        private void SetShape(Func<double, (double, double)[]> shape)
        {
            int i = list.SelectedIndex;
            double repeats = Math.Max(ValueDialog.Parse(period.Text) ?? 0, 0);
            curves[i] = (curves[i].From, curves[i].Curve with { Period = repeats, Points = shape(repeats > 0 ? repeats : 1) });
            ShowCurve();
        }

        private void MakePulses()
        {
            int i = list.SelectedIndex;
            if (pulses.ShowDialog(this) != DialogResult.OK) return;
            curves[i] = (curves[i].From, pulses.Curve with { Name = curves[i].Curve.Name });
            ShowCurve();
        }

        // Measured values: a time and a factor in each row
        private void LoadFile()
        {
            using (var dialog = new OpenFileDialog { Filter = "Tables (*.csv;*.txt)|*.csv;*.txt|All Files (*.*)|*.*" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    Paste(File.ReadAllText(dialog.FileName));
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
        }

        private void ShowCurve()
        {
            isShowing = true;
            details.Enabled = list.SelectedIndex >= 0;
            grid.Rows.Clear();
            if (list.SelectedIndex >= 0)
            {
                var c = curves[list.SelectedIndex].Curve;
                name.Text = c.Name;
                period.Text = c.Period.ToString("R", CultureInfo.CurrentCulture);
                foreach (var (time, factor) in c.Points) grid.Rows.Add(time.ToString("R", CultureInfo.CurrentCulture), factor.ToString("R", CultureInfo.CurrentCulture));
            }
            else name.Text = period.Text = "";
            isShowing = false;
            ReadCurve();
        }

        // Takes over what is in the fields; the last valid state stays while something is wrong.
        private void ReadCurve()
        {
            if (isShowing) return;
            isValid = true;
            if (list.SelectedIndex < 0)
            {
                chart.Display("", Array.Empty<(double, double)>());
                return;
            }

            double? repeats = ValueDialog.Parse(period.Text);
            Mark(period, repeats is >= 0);
            Mark(name, name.Text.Trim().Length > 0);
            var points = new List<(double, double)>();
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow) continue;
                double? time = ValueDialog.Parse(row.Cells[0].Value?.ToString() ?? ""), factor = ValueDialog.Parse(row.Cells[1].Value?.ToString() ?? "");
                row.Cells[0].Style.ForeColor = time == null ? Theme.Load : Theme.Text;
                row.Cells[1].Style.ForeColor = factor == null ? Theme.Load : Theme.Text;
                if (time == null || factor == null) isValid = false;
                else points.Add((time.Value, factor.Value));
            }
            if (!isValid) return;

            var curve = new TimeCurve(name.Text.Trim(), repeats.Value, points.ToArray());
            try
            {
                curve.Validate();
            }
            catch (InvalidOperationException e)
            {
                isValid = false;
                chart.Display(e.Message, Array.Empty<(double, double)>());
                return;
            }
            int i = list.SelectedIndex;
            curves[i] = (curves[i].From, curve);
            if (!list.Items[i].Equals(curve.Name))
            {
                isShowing = true;
                list.Items[i] = curve.Name;
                isShowing = false;
            }

            // two rounds, so the repetition can be seen
            var line = new List<(double, double)>();
            double length = curve.Period > 0 ? curve.Period : curve.Points[^1].Time * 1.15 + (curve.Points[^1].Time == 0 ? 1 : 0);
            for (int round = 0; round < (curve.Period > 0 ? 2 : 1); round++)
                line.AddRange(curve.Points.Prepend((Time: 0, curve.Points[0].Factor)).Append((Time: length, curve.Points[^1].Factor)).Select(p => (round * length + p.Time, p.Factor)));
            chart.Display(curve.Period > 0 ? "Factor (two rounds)" : "Factor", line);

            void Mark(TextBox box, bool ok)
            {
                box.ForeColor = ok ? Theme.Text : Theme.Load;
                isValid &= ok;
            }
        }

        private void Paste(string text)
        {
            var rows = text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(l.IndexOfAny(new[] { '\t', ';' }) < 0 ? new[] { ',' } : new[] { '\t', ';' }))
                .Where(c => c.Length >= 2 && ValueDialog.Parse(c[0]) != null && ValueDialog.Parse(c[1]) != null).ToList(); // leaves out headings
            if (rows.Count == 0 || list.SelectedIndex < 0)
            {
                System.Media.SystemSounds.Beep.Play();
                return;
            }
            isShowing = true;
            grid.Rows.Clear();
            foreach (var row in rows) grid.Rows.Add(row[0].Trim(), row[1].Trim());
            isShowing = false;
            ReadCurve();
        }

        private bool Check()
        {
            grid.EndEdit();
            ReadCurve();
            if (!isValid) System.Media.SystemSounds.Beep.Play();
            return isValid;
        }
    }
}
