using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;

namespace FEMaster.Form
{
    /// <summary>Small window at the mouse pointer that asks for numbers.</summary>
    internal sealed class ValueDialog : System.Windows.Forms.Form
    {
        private readonly TextBox[] boxes;
        private readonly bool optional;
        private ComboBox curveBox;

        /// <summary>Returns the entered numbers, or null if the user cancelled.</summary>
        public static double[] Ask(IWin32Window owner, string title, params (string Label, double Value)[] fields)
        {
            using (var dialog = new ValueDialog(title, fields))
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.boxes.Select(b => Parse(b.Text).Value).ToArray() : null;
        }

        /// <summary>Asks for the numbers of a load and the time curve it follows (0 = none). The last choice opens the curves, which returns the new names. Optional fields may be empty, which is NaN. Weather makes a curve and the numbers that belong to it.</summary>
        public static (double[] Values, int Curve)? AskWithCurve(IWin32Window owner, string title, string[] curves, int curve, Func<string[]> editCurves, bool optional,
            Func<(double[] Values, string[] Names)?> weather, params (string Label, double Value)[] fields)
        {
            using (var dialog = new ValueDialog(title, fields, optional))
            {
                dialog.AddCurves(curves, curve, editCurves, weather);
                return dialog.ShowDialog(owner) == DialogResult.OK ? (dialog.boxes.Select(b => Parse(b.Text) ?? double.NaN).ToArray(), dialog.curveBox.SelectedIndex) : null;
            }
        }

        private void AddCurves(string[] curves, int curve, Func<string[]> edit, Func<(double[] Values, string[] Names)?> weather)
        {
            var table = (TableLayoutPanel)Controls[0];
            curveBox = Theme.Choice("Changes with time");
            var label = new Label { Text = "Changes with time", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) };
            Fill(curves, curve);
            int last = curve, count = curves.Length;
            curveBox.SelectionChangeCommitted += (s, e) =>
            {
                if (curveBox.SelectedIndex == curveBox.Items.Count - 1)
                {
                    if (edit() is { } names) Fill(names, names.Length > count ? names.Length : 0);
                    else curveBox.SelectedIndex = last;
                }
                else if (curveBox.SelectedIndex > count)
                {
                    if (weather() is { } made)
                    {
                        Fill(made.Names, made.Names.Length);
                        for (int i = 0; i < boxes.Length; i++) boxes[i].Text = made.Values[i].ToString("R", CultureInfo.CurrentCulture);
                    }
                    else curveBox.SelectedIndex = last;
                }
                last = curveBox.SelectedIndex;
            };
            var buttons = table.Controls[table.Controls.Count - 1];
            table.Controls.Add(label);
            table.Controls.Add(curveBox);
            table.Controls.SetChildIndex(buttons, table.Controls.Count - 1);

            void Fill(string[] names, int selected)
            {
                count = names.Length;
                curveBox.Items.Clear();
                curveBox.Items.Add("No");
                curveBox.Items.AddRange(names);
                if (weather != null) curveBox.Items.Add("Weather of a day...");
                curveBox.Items.Add("New curve...");
                curveBox.SelectedIndex = selected;
            }
        }

        private ValueDialog(string title, (string Label, double Value)[] fields, bool optional = false)
        {
            this.optional = optional;
            Theme.Dialog(this);
            Text = title;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            StartPosition = FormStartPosition.Manual;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(12);

            var table = NewTable();
            boxes = fields.Select(f => AddField(table, f.Label, f.Value)).ToArray();
            table.Controls.Add(OkCancel(this, () => boxes.All(b => (this.optional && string.IsNullOrWhiteSpace(b.Text)) || Check(b))));
            table.SetColumnSpan(table.Controls[table.Controls.Count - 1], 2);
            Controls.Add(table);

            Load += (s, e) =>
            {
                var area = Screen.FromPoint(MousePosition).WorkingArea;
                Location = new Point(Math.Clamp(MousePosition.X + 16, area.Left, Math.Max(area.Left, area.Right - Width)),
                    Math.Clamp(MousePosition.Y + 16, area.Top, Math.Max(area.Top, area.Bottom - Height)));
            };
        }

        internal static TableLayoutPanel NewTable() => new TableLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Dock = DockStyle.Fill
        };

        internal static TextBox AddField(TableLayoutPanel table, string label, double value)
        {
            var box = new TextBox
            {
                Text = double.IsNaN(value) ? "" : value.ToString("R", CultureInfo.CurrentCulture), Width = 150, BackColor = Theme.Field, ForeColor = Theme.Text,
                BorderStyle = BorderStyle.FixedSingle, AccessibleName = label
            };
            table.Controls.Add(new Label { Text = label, AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) });
            table.Controls.Add(box);
            return box;
        }

        internal static FlowLayoutPanel OkCancel(System.Windows.Forms.Form form, Func<bool> isValid)
        {
            Button ok = Theme.Button("OK", DialogResult.OK), cancel = Theme.Button("Cancel", DialogResult.Cancel);
            var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Anchor = AnchorStyles.Right, Margin = new Padding(0, 10, 0, 0) };
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(ok);
            form.AcceptButton = ok;
            form.CancelButton = cancel;
            form.FormClosing += (s, e) => e.Cancel = form.DialogResult == DialogResult.OK && !isValid();
            return buttons;
        }

        // Both decimal separators are accepted.
        internal static double? Parse(string text)
            => double.TryParse(text.Trim().Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && double.IsFinite(v) ? v : (double?)null;

        /// <summary>The rows of a pasted table or a file that begin with this many numbers; headings are left out.</summary>
        internal static string[][] ReadTable(string text, int columns)
            => text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(l => l.Split(l.IndexOfAny(new[] { '\t', ';' }) < 0 ? new[] { ',' } : new[] { '\t', ';' }).Select(v => v.Trim()).ToArray())
                .Where(r => r.Length >= columns && r.Take(columns).All(v => Parse(v) != null)).ToArray();

        /// <summary>Lets the user pick a file with a table; null if there is none to read.</summary>
        internal static string AskTableFile(System.Windows.Forms.Form owner)
        {
            using (var dialog = new OpenFileDialog { Filter = "Tables (*.csv;*.txt)|*.csv;*.txt|All Files (*.*)|*.*" })
            {
                if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
                try
                {
                    return File.ReadAllText(dialog.FileName);
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
                {
                    MessageBox.Show(owner, ex.Message, owner.Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return null;
                }
            }
        }

        internal static bool Check(TextBox box)
        {
            if (Parse(box.Text) != null) return true;
            System.Media.SystemSounds.Beep.Play();
            box.Focus();
            box.SelectAll();
            return false;
        }
    }

    /// <summary>Asks for the problem type and the material of a new project.</summary>
    internal sealed class NewProjectDialog : System.Windows.Forms.Form
    {
        private static readonly (string Name, double E, double Nu)[] Materials =
            { ("Steel", 210000, 0.3), ("Aluminium", 70000, 0.33), ("Concrete", 30000, 0.2) };

        private readonly RadioButton[] types;
        private readonly TextBox modulus, poisson, thickness;

        public Model Model => new Model
        {
            ProblemType = (ProblemTypes)types.First(t => t.Checked).Tag,
            YoungModulus = ValueDialog.Parse(modulus.Text).Value,
            PoissonRatio = ValueDialog.Parse(poisson.Text).Value,
            Thickness = ValueDialog.Parse(thickness.Text).Value
        };

        public NewProjectDialog()
        {
            Theme.Dialog(this);
            Text = "New project";
            FormBorderStyle = FormBorderStyle.FixedDialog;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            Padding = new Padding(16);

            float scale = DeviceDpi / 96f;
            var cards = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, 0, 0, 12) };
            types = new[]
            {
                Card(ProblemTypes.PlaneStress, "Thin plate loaded\nin its own plane"),
                Card(ProblemTypes.PlaneStrain, "Long body, the same\nin every section"),
                Card(ProblemTypes.Axisymmetric, "Body of revolution:\ndraw half its section")
            };
            cards.Controls.AddRange(types);

            var fields = ValueDialog.NewTable();
            fields.Dock = DockStyle.None;
            var material = Theme.Choice("Material");
            material.Items.AddRange(Materials.Select(m => (object)m.Name).ToArray());
            fields.Controls.Add(new Label { Text = "Material", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(3, 6, 12, 6) });
            fields.Controls.Add(material);
            modulus = ValueDialog.AddField(fields, "Young's modulus", 0);
            poisson = ValueDialog.AddField(fields, "Poisson's ratio", 0);
            thickness = ValueDialog.AddField(fields, "Thickness", 1);
            material.SelectedIndexChanged += (s, e) =>
            {
                modulus.Text = Materials[material.SelectedIndex].E.ToString(CultureInfo.CurrentCulture);
                poisson.Text = Materials[material.SelectedIndex].Nu.ToString(CultureInfo.CurrentCulture);
            };
            material.SelectedIndex = 0;

            var all = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Dock = DockStyle.Fill };
            all.Controls.Add(new Label { Text = "What kind of problem is it?", Font = new Font("Segoe UI Semibold", 12), AutoSize = true, Margin = new Padding(3, 0, 3, 10) });
            all.Controls.Add(cards);
            all.Controls.Add(fields);
            all.Controls.Add(new Label { Text = "Use matching units, for example mm, N and MPa.", AutoSize = true, ForeColor = Theme.Dim, Margin = new Padding(3, 8, 3, 0) });
            all.Controls.Add(ValueDialog.OkCancel(this, IsValid));
            Controls.Add(all);

            foreach (var t in types) t.CheckedChanged += (s, e) => thickness.Enabled = !types[2].Checked; // a full ring has none
            types[0].Checked = true;

            RadioButton Card(ProblemTypes type, string text)
            {
                var card = new RadioButton
                {
                    Appearance = Appearance.Button, Tag = type, Text = Names.Of(type) + "\n" + text, Image = Icons.Problem(type, scale),
                    TextImageRelation = TextImageRelation.ImageAboveText, TextAlign = ContentAlignment.BottomCenter, ImageAlign = ContentAlignment.TopCenter,
                    Size = new Size((int)(178 * scale), (int)(165 * scale)), FlatStyle = FlatStyle.Flat, BackColor = Theme.Field, Margin = new Padding(4)
                };
                card.FlatAppearance.BorderColor = Theme.Border;
                card.FlatAppearance.CheckedBackColor = Theme.Accent;
                card.FlatAppearance.MouseOverBackColor = Theme.Hover;
                return card;
            }
        }

        private bool IsValid()
        {
            if (!ValueDialog.Check(modulus) || !ValueDialog.Check(poisson) || !ValueDialog.Check(thickness)) return false;
            try
            {
                Model.ValidateMaterial();
                return true;
            }
            catch (InvalidOperationException e)
            {
                MessageBox.Show(this, e.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }
        }
    }
}
