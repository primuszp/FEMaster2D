using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>Finds the values of a material from a table of measurements and shows how well they agree.</summary>
    internal sealed class FitDialog : System.Windows.Forms.Form
    {
        private enum Kind { Stiffness, Strength, RepeatedLoad }

        private static readonly (string[] Columns, int Needed, string Sample, string Help)[] Kinds =
        {
            (new[] { "Temperature", "Frequency", "Modulus", "Phase angle (\u00b0)" }, 3, "fit-stiffness.csv",
                "Stress amplitude divided by strain amplitude under a load that swings, at several frequencies and best at several temperatures.\n"
                + "The phase angle may stay empty. Gives Young's modulus, the relaxation terms and the WLF constants."),
            (new[] { "Confinement", "Axial stress", "Strain rate" }, 3, "fit-strength.csv",
                "The largest axial stress of each compression test, with the confinement in it, and the strain rate of the test.\n"
                + "Several confinements give the friction angle, several rates the viscosity; without them these stay as they are."),
            (new[] { "Confinement", "Axial stress", "Strain per cycle" }, 3, null,
                "The peak axial stress of the pulses, with the confinement in it, and the permanent strain that each cycle adds where the curve is straight.\n"
                + "One stress gives the viscosity for the present strength; two or more give the strength as well.")
        };

        private readonly Model model;
        private readonly ComboBox kind, material, shape;
        private readonly TextBox temperature, duration;
        private readonly Label temperatureLabel, help, result;
        private readonly Control[] ofPulses;
        private readonly DataGridView grid;
        private readonly Chart chart = new Chart { Dock = DockStyle.Fill };
        private readonly Button example;
        private bool isFilling;

        /// <summary>Null while there is nothing to take over.</summary>
        public MaterialFit Fit { get; private set; }

        public int MaterialIndex => material.SelectedIndex;

        public FitDialog(Model model)
        {
            this.model = model;
            Theme.Dialog(this);
            Text = "Fit material to tests";
            ClientSize = new Size(LogicalToDeviceUnits(960), LogicalToDeviceUnits(560));
            MinimumSize = new Size(LogicalToDeviceUnits(860), LogicalToDeviceUnits(500));
            Padding = new Padding(LogicalToDeviceUnits(12));

            var fields = ValueDialog.NewTable();
            kind = Choice("Tests", "Stiffness over frequency", "Strength", "Repeated load");
            material = Choice("Material", model.Materials.Select((_, i) => Names.Material(i, model)).ToArray());
            temperature = ValueDialog.AddField(fields, "Temperature", model.InitialTemperature);
            temperatureLabel = (Label)fields.Controls[fields.Controls.Count - 2];
            shape = Choice("Shape of a pulse", "Haversine (sin\u00b2)", "Half sine", "Triangle", "Trapezoid", "Block");
            duration = ValueDialog.AddField(fields, "Duration of a pulse", 0.1);
            ofPulses = fields.Controls.Cast<Control>().TakeLast(4).ToArray();
            foreach (var box in new[] { temperature, duration })
            {
                box.Width = LogicalToDeviceUnits(200);
                box.TextChanged += (s, e) => Clear();
            }

            grid = Theme.Grid("Measured values");
            grid.CellValueChanged += (s, e) => Clear();
            grid.UserDeletedRow += (s, e) => Clear();
            grid.KeyDown += (s, e) =>
            {
                if (e.KeyData != (Keys.Control | Keys.V)) return;
                Paste(Clipboard.GetText());
                e.Handled = true;
            };
            example = CurvesDialog.Tool("Example", () => Paste(File.ReadAllText(SamplePath)));
            var run = CurvesDialog.Tool("Fit", Run);
            run.BackColor = Theme.Accent;
            var tools = CurvesDialog.Row(run, CurvesDialog.Tool("From file...", () => { if (ValueDialog.AskTableFile(this) is { } text) Paste(text); }), example);

            var left = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            left.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            left.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            left.Controls.Add(fields);
            left.Controls.Add(CurvesDialog.Column(grid, tools));
            result = new Label { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(3, 8, 3, 0) };

            var all = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3 };
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
            all.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
            all.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            all.Controls.Add(left, 0, 0);
            all.Controls.Add(CurvesDialog.Column(chart, result), 1, 0);
            help = new Label { AutoSize = true, ForeColor = Theme.Dim, Margin = new Padding(3, 8, 3, 0) };
            all.Controls.Add(help, 0, 1);
            all.SetColumnSpan(help, 2);
            var buttons = ValueDialog.OkCancel(this, () =>
            {
                grid.EndEdit();
                if (Fit == null) Run();
                if (Fit == null) System.Media.SystemSounds.Beep.Play();
                return Fit != null;
            });
            all.Controls.Add(buttons, 0, 2);
            all.SetColumnSpan(buttons, 2);
            AcceptButton = null; // Enter belongs to the table
            Controls.Add(all);

            kind.SelectedIndexChanged += (s, e) => ShowKind();
            material.SelectedIndexChanged += (s, e) => Clear();
            shape.SelectedIndexChanged += (s, e) => Clear();
            ShowKind();

            ComboBox Choice(string label, params string[] names)
            {
                var box = Theme.Choice(label);
                box.Width = LogicalToDeviceUnits(200);
                box.Items.AddRange(names);
                box.SelectedIndex = 0;
                fields.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) });
                fields.Controls.Add(box);
                return box;
            }
        }

        private Kind Tests => (Kind)kind.SelectedIndex;

        private string SamplePath => Path.Combine(AppContext.BaseDirectory, "Samples", Kinds[kind.SelectedIndex].Sample ?? "-");

        private void ShowKind()
        {
            isFilling = true;
            grid.Rows.Clear();
            grid.Columns.Clear();
            foreach (string name in Kinds[kind.SelectedIndex].Columns) grid.Columns[grid.Columns.Add(name, name)].SortMode = DataGridViewColumnSortMode.NotSortable;
            isFilling = false;
            temperatureLabel.Text = Tests == Kind.Stiffness ? "Reference temperature" : "Temperature of the tests";
            foreach (var c in ofPulses) c.Visible = Tests == Kind.RepeatedLoad;
            example.Visible = File.Exists(SamplePath);
            help.Text = Kinds[kind.SelectedIndex].Help + "\nRows can be pasted from a spreadsheet. Stresses, times and temperatures in the units of the model.";
            Clear();
        }

        private void Clear()
        {
            if (isFilling) return;
            Fit = null;
            chart.Display("", Array.Empty<(double, double)>());
            result.ForeColor = Theme.Dim;
            result.Text = "Enter or paste the measured values, then press Fit.";
        }

        private void Paste(string text)
        {
            var rows = ValueDialog.ReadTable(text, Kinds[kind.SelectedIndex].Needed);
            if (rows.Length == 0)
            {
                System.Media.SystemSounds.Beep.Play();
                return;
            }
            isFilling = true;
            grid.Rows.Clear();
            foreach (var row in rows) grid.Rows.Add(row.Take(grid.Columns.Count).ToArray<object>());
            isFilling = false;
            Run();
        }

        private void Run()
        {
            grid.EndEdit();
            Clear();
            int needed = Kinds[kind.SelectedIndex].Needed;
            var rows = new List<double[]>();
            bool isRead = Mark(temperature) & (Tests != Kind.RepeatedLoad || Mark(duration));
            foreach (DataGridViewRow row in grid.Rows)
            {
                if (row.IsNewRow) continue;
                var values = row.Cells.Cast<DataGridViewCell>().Select(c =>
                {
                    string text = c.Value?.ToString() ?? "";
                    double? v = ValueDialog.Parse(text);
                    bool ok = v != null || (c.ColumnIndex >= needed && text.Trim() == "");
                    c.Style.ForeColor = ok ? Theme.Text : Theme.Load;
                    isRead &= ok;
                    return v ?? double.NaN;
                }).ToArray();
                rows.Add(values);
            }
            if (!isRead)
            {
                Fail("Check the red and empty entries.");
                return;
            }

            var start = model.Materials[material.SelectedIndex];
            double at = ValueDialog.Parse(temperature.Text).Value;
            Cursor = Cursors.WaitCursor;
            try
            {
                if (Tests == Kind.Stiffness)
                {
                    var tests = rows.Select(r => new StiffnessTest(r[0], r[1], r[2], r[3])).ToArray();
                    Fit = MaterialFit.Stiffness(start, tests, at);
                    ShowStiffness(tests, at);
                }
                else
                {
                    var tests = rows.Select(r => new StrengthTest(r[0], r[1], r[2])).ToArray();
                    bool isRepeated = Tests == Kind.RepeatedLoad;
                    Fit = isRepeated ? MaterialFit.RepeatedLoad(start, tests, at, (PulseShape)shape.SelectedIndex, ValueDialog.Parse(duration.Text).Value) : MaterialFit.Strength(start, tests, at);
                    var measured = tests.Select(t => isRepeated ? t.Rate : t.Stress).ToArray();
                    double low = measured.Concat(Fit.Computed).Min(), high = measured.Concat(Fit.Computed).Max();
                    chart.Display($"{(isRepeated ? "Strain per cycle" : "Axial stress")}: computed over measured; the line is full agreement", new[] { (low, low), (high, high) }, measured.Zip(Fit.Computed).ToArray(), isRepeated);
                    var law = Fit.Material.Plasticity;
                    string limit = law.YieldStress > 0 ? $"Yield stress {law.YieldStress:G4}" : $"Cohesion {law.Cohesion:G4}, friction angle {law.Friction:G4}\u00b0, dilation angle 0";
                    result.Text = $"{limit}\nViscosity {law.Viscosity:G4}{(start.Thermal.C1 != 0 ? $" at {start.Thermal.Reference:G4}\u00b0" : "")}\nMean deviation {Fit.Error:P1}";
                }
                result.ForeColor = Theme.Text;
            }
            catch (InvalidOperationException e)
            {
                Fit = null;
                Fail(e.Message);
            }
            finally
            {
                Cursor = Cursors.Default;
            }

            void Fail(string message)
            {
                result.ForeColor = Theme.Load;
                result.Text = message;
            }

            static bool Mark(TextBox box)
            {
                bool ok = ValueDialog.Parse(box.Text) != null;
                box.ForeColor = ok ? Theme.Text : Theme.Load;
                return ok;
            }
        }

        // All tests as if they were made at the reference temperature, faster or slower.
        private void ShowStiffness(StiffnessTest[] tests, double at)
        {
            var m = Fit.Material;
            var dots = tests.Select(t => (t.Frequency * m.Thermal.Shift(t.Temperature), t.Modulus)).ToArray();
            double low = Math.Log10(dots.Min(d => d.Item1)), high = Math.Log10(dots.Max(d => d.Item1));
            var line = Enumerable.Range(0, 201).Select(i => Math.Pow(10, low + (high - low) * i / 200)).Select(f => (f, MaterialFit.Modulus(m, at, f).Size)).ToArray();
            chart.Display($"Modulus over frequency at {at:G4}\u00b0", line, dots, true);
            result.Text = $"Young's modulus {m.YoungModulus:G5}, falling to {m.YoungModulus * (1 - m.Relaxation.Sum(t => t.Share)):G3} in {m.Relaxation.Length} terms\n"
                + (m.Thermal.C1 == 0 ? "One temperature only: the same at every temperature" : $"WLF: C1 {m.Thermal.C1:G4}, C2 {m.Thermal.C2:G4}, reference {at:G4}\u00b0") + $"\nMean deviation {Fit.Error:P1}";
        }
    }
}
