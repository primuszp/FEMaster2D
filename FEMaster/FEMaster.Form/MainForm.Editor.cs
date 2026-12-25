using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;
using FEMaster.Core;
using FEMaster.Form.Drawing;

namespace FEMaster.Form
{
    // Editing commands, toolbar and property panel.
    public partial class MainForm
    {
        private const string FileFilter = "FEM Files (*.fem)|*.fem|All Files|*.*";

        private EditTool editTool;
        private PropertyPanel properties;
        private ToolStripDropDownButton resultButton;
        private ToolStripButton[] modeButtons;
        private ToolStrip toolBar;
        private readonly List<(ToolStripItem Item, Func<int, Bitmap> Draw)> icons = new List<(ToolStripItem, Func<int, Bitmap>)>();
        private ListBox conditionList;
        private Label conditionLabel;
        private Panel timeBar;
        private TrackBar timeSlider;
        private Label timeLabel;
        private Chart history, sectionChart;
        private Panel sectionBar;
        private CheckBox severalTimes;
        private ToolStripItem undoItem, redoItem, meshItem, undoButton, redoButton, meshButton, runButton;
        private string fileName;
        private bool isAnalysing;

        private void InitializeEditor()
        {
            Font = new Font("Segoe UI", 9);
            BackColor = Theme.Bar;
            ForeColor = Theme.Text;
            Theme.DarkTitleBar(this);
            menuStrip.Renderer = statusStrip.Renderer = new ThemeRenderer();

            editTool = new EditTool(editor, meshEntity, viewport);
            editTool.EditFailed += message =>
            {
                System.Media.SystemSounds.Beep.Play();
                statusLabel.Text = message;
            };
            editTool.SelectionChanged += OnSelectionChanged;
            editTool.SectionChanged += UpdateSection;
            editTool.AskLoad = AskLoad;
            scene.Attach(editTool);

            BuildMenus();
            BuildToolbar();
            ScaleBars();

            properties = new PropertyPanel { Dock = DockStyle.Fill };
            conditionList = new ListBox
            {
                Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(170), IntegralHeight = false, BorderStyle = BorderStyle.None,
                BackColor = Theme.Panel, ForeColor = Theme.Text, AccessibleName = "Supports and loads"
            };
            Theme.DarkScrollBars(conditionList);
            conditionList.SelectedIndexChanged += (s, e) =>
            {
                editTool.SelectedCondition = SelectedCondition;
                scene.Invalidate();
            };
            conditionList.DoubleClick += (s, e) => { if (SelectedCondition is { } c) editTool.EditCondition(c); };
            conditionList.KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Delete && SelectedCondition is { } c) editTool.SetCondition(c with { X = 0, Y = 0 });
            };

            var side = new Panel { Dock = DockStyle.Right, Width = LogicalToDeviceUnits(290), BackColor = Theme.Bar, Padding = new Padding(1, 0, 0, 0) };
            side.Controls.Add(properties);
            side.Controls.Add(conditionLabel = new Label
            {
                Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(42), Padding = new Padding(6, 6, 0, 0), ForeColor = Theme.Dim
            });
            side.Controls.Add(conditionList);
            Controls.Add(side);
            // Docking runs from the last control to the first: bars, then the panel, then the viewport.
            Controls.SetChildIndex(viewport, 0);
            Controls.SetChildIndex(side, 1);
            var divider = new Splitter { Dock = DockStyle.Right, Width = LogicalToDeviceUnits(4), MinSize = LogicalToDeviceUnits(220), MinExtra = LogicalToDeviceUnits(300), BackColor = Theme.Bar };
            Controls.Add(divider);
            Controls.SetChildIndex(divider, 1);
            BuildTimeBar();
            BuildSectionBar();

            viewport.KeyDown += OnViewportKeyDown;
            viewport.MouseMove += (s, e) =>
            {
                var (x, y) = editTool.Snap(e.Location);
                coordinateLabel.Text = FormattableString.CurrentCulture($"{Names.Axes(model).X} {x:G6}   {Names.Axes(model).Y} {y:G6}");
            };
            editor.Changed += () =>
            {
                statusLabel.Text = "Ready";
                UpdateUi();
            };
            FormClosing += (s, e) => e.Cancel = !ConfirmDiscard();
            Shown += (s, e) => FitToView();

            SetMode(EditMode.Select);
            OnSelectionChanged();
            UpdateUi();
        }

        // Below the drawing, only while there are results at several times.
        private void BuildTimeBar()
        {
            timeSlider = new TrackBar { Dock = DockStyle.Fill, TickStyle = TickStyle.None, LargeChange = 5, BackColor = Theme.Bar, AccessibleName = "Time of the shown results" };
            timeLabel = new Label { Dock = DockStyle.Right, Width = LogicalToDeviceUnits(330), TextAlign = ContentAlignment.MiddleLeft, ForeColor = Theme.Text };
            history = new Chart { Dock = DockStyle.Fill };
            var row = new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(32) };
            row.Controls.Add(timeSlider);
            row.Controls.Add(timeLabel);
            timeBar = new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(150), BackColor = Theme.Bar, Visible = false };
            timeBar.Controls.Add(history);
            timeBar.Controls.Add(row);
            timeSlider.Scroll += (s, e) => // the user only, not a change of the range
            {
                if (timeSlider.Value == model.CurrentStep || timeSlider.Value >= model.TimeSteps.Length) return;
                model.ShowTimeStep(timeSlider.Value);
                UpdateTime();
                OnSelectionChanged(); // both show results too
                scene.Invalidate();
            };
            Controls.Add(timeBar);
            Controls.SetChildIndex(timeBar, 1);
        }

        // Below the drawing, while there is a line and results.
        private void BuildSectionBar()
        {
            sectionChart = new Chart { Dock = DockStyle.Fill };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Right, Width = LogicalToDeviceUnits(110), FlowDirection = FlowDirection.TopDown, Padding = new Padding(4) };
            Button save = Theme.Button("Save CSV...", DialogResult.None), close = Theme.Button("Close", DialogResult.None);
            save.Click += (s, e) => SaveSection();
            close.Click += (s, e) => editTool.SetSection(null);
            severalTimes = new CheckBox { Text = "Several times", AutoSize = true, ForeColor = Theme.Text, Margin = new Padding(3, 8, 3, 3) };
            severalTimes.CheckedChanged += (s, e) =>
            {
                sectionBar.Height = LogicalToDeviceUnits(severalTimes.Checked ? 280 : 170);
                UpdateSection();
            };
            buttons.Controls.Add(save);
            buttons.Controls.Add(close);
            buttons.Controls.Add(severalTimes);
            sectionBar = new Panel { Dock = DockStyle.Bottom, Height = LogicalToDeviceUnits(170), BackColor = Theme.Bar, Visible = false };
            sectionBar.Controls.Add(sectionChart);
            sectionBar.Controls.Add(buttons);
            Controls.Add(sectionBar);
            Controls.SetChildIndex(sectionBar, 1);
        }

        private List<SectionPoint[]> CutModel() => editTool.Section is { } line ? model.Section(line.A, line.B) : new List<SectionPoint[]>();

        private void UpdateSection()
        {
            bool isShown = sectionBar.Visible = model.HasResults && editTool.Section != null;
            if (!isShown) return;
            var type = meshEntity.ShowResult;
            var runs = CutModel();
            string title = runs.Count == 0 ? "The line does not cross the body" : type == ResultType.None ? "Pick a result to see it along the line A - B" : $"{Names.Of(type, model)} along A - B";
            severalTimes.Visible = model.TimeSteps.Length > 1;
            if (type == ResultType.None || runs.Count == 0)
            {
                sectionChart.Display(title, Array.Empty<(double, double)>());
                return;
            }
            var others = new List<(string, IReadOnlyList<(double, double)>)>();
            if (severalTimes.Visible && severalTimes.Checked)
            {
                const int count = 8;
                int shown = model.CurrentStep;
                double end = model.TimeSteps[^1].Time;
                foreach (int step in Enumerable.Range(0, count).Select(k => Enumerable.Range(0, model.TimeSteps.Length).MinBy(i => Math.Abs(model.TimeSteps[i].Time - k * end / count))).Distinct())
                {
                    model.ShowTimeStep(step);
                    others.Add((Names.Time(model.TimeSteps[step].Time, model), Line()));
                }
                model.ShowTimeStep(shown);
            }
            sectionChart.Display(title, Line(), others: others);

            (double, double)[] Line()
            {
                var values = model.GetCornerValues(type, out _, out _);
                return runs.SelectMany(r => r.Select(p => (p.Distance, p.Of(values))).Append((r[^1].Distance, double.NaN))).ToArray();
            }
        }

        private void SaveSection() => SaveTable("section", w => CsvExport.Section(w, model, CutModel(), CultureInfo.CurrentCulture));

        private void SaveTable(string name, Action<TextWriter> write)
        {
            using (var dialog = new SaveFileDialog { Filter = "CSV Files (*.csv)|*.csv", DefaultExt = "csv", FileName = $"{Path.GetFileNameWithoutExtension(fileName ?? "model")}-{name}.csv" })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                // Excel needs the mark at the start to read the Greek letters
                if (TryWrite(() => { using (var writer = new StreamWriter(dialog.FileName, false, new UTF8Encoding(true))) write(writer); }))
                    statusLabel.Text = "Saved " + Path.GetFileName(dialog.FileName);
            }
        }

        private void UpdateTime()
        {
            bool hasTime = timeBar.Visible = model.TimeSteps.Length > 1;
            if (!hasTime) return;
            timeSlider.Maximum = model.TimeSteps.Length - 1;
            timeSlider.Value = model.CurrentStep;
            var step = model.TimeSteps[model.CurrentStep];
            timeLabel.Text = $"t = {Names.Time(step.Time, model)}   {(step.IsLoaded ? "loaded" : "unloaded")}   largest displacement {step.LargestDisplacement:G4}";
            history.Mark(step.Time);
        }

        // The shown result at the selected node, or the largest displacement.
        private void UpdateHistory()
        {
            UpdateSection();
            if (model.TimeSteps.Length < 2) return;
            var type = meshEntity.ShowResult;
            if (editTool.Selection.Count == 1 && type != ResultType.None)
            {
                int node = editTool.Selection.First();
                history.Display($"{Names.Of(type, model)} at node {node + 1}", model.History(type, node));
            }
            else history.Display("Largest displacement   (select one node to see the shown result there)", model.TimeSteps.Select(s => (s.Time, s.LargestDisplacement)).ToArray());
        }

        private readonly ToolStripStatusLabel coordinateLabel = new ToolStripStatusLabel();

        private void BuildMenus()
        {
            fileMenu.DropDownItems.Insert(0, Command("&New", (s, e) => NewFile(), Keys.Control | Keys.N));
            fileMenu.DropDownItems.Insert(1, new ToolStripMenuItem("&Pavement...", null, (s, e) => EditPavement()) { ToolTipText = "A pavement of any number of layers, with its mesh; changes the present one if the model is a pavement" });
            var examples = new ToolStripMenuItem("E&xamples");
            string folder = Path.Combine(AppContext.BaseDirectory, "Samples");
            foreach (string path in Directory.Exists(folder) ? Directory.GetFiles(folder, "*.fem") : Array.Empty<string>())
                examples.DropDownItems.Add(new ToolStripMenuItem(Path.GetFileNameWithoutExtension(path), null, (s, e) => { if (ConfirmDiscard()) OpenFile(path, true); }));
            examples.Enabled = examples.DropDownItems.Count > 0;
            fileMenu.DropDownItems.Insert(3, examples);
            fileMenu.DropDownItems.Insert(4, Command("&Save", (s, e) => Save(fileName), Keys.Control | Keys.S));
            fileMenu.DropDownItems.Insert(5, Command("Save Mo&del As...", (s, e) => Save(null), Keys.Control | Keys.Shift | Keys.S));

            var edit = new ToolStripMenuItem("&Edit");
            edit.DropDownItems.Add(undoItem = Command("&Undo", (s, e) => editor.Undo(), Keys.Control | Keys.Z));
            edit.DropDownItems.Add(redoItem = Command("&Redo", (s, e) => editor.Redo(), Keys.Control | Keys.Y));
            // The keys of these two work in the viewport only, so they stay usable in the property panel.
            edit.DropDownItems.Add(new ToolStripMenuItem("&Delete Selection", null, (s, e) => editTool.DeleteSelection()) { ShortcutKeyDisplayString = "Del" });
            edit.DropDownItems.Add(new ToolStripMenuItem("Select &All Nodes", null, (s, e) => editTool.SelectAll()) { ShortcutKeyDisplayString = "Ctrl+A" });
            edit.DropDownItems.Add(new ToolStripSeparator());
            edit.DropDownItems.Add(new ToolStripMenuItem("&Fit Material to Tests...", null, (s, e) => FitMaterial()) { ToolTipText = "Stiffness over time and temperature, strength and viscosity from measured tables" });
            menuStrip.Items.Insert(1, edit);

            analyseMenu.DropDownItems.Add(new ToolStripMenuItem("&Climate and Traffic of a Year...", null, (s, e) => EditYear()) { ToolTipText = "What temperature and traffic do to a pavement, added up over the months and the time of day" });
            analyseMenu.DropDownItems.Add(new ToolStripMenuItem("&Vehicles...", null, (s, e) => EditVehicles()) { ToolTipText = "What trucks do to a pavement with all their axles, one after the other, and which of them does the damage" });
            analyseMenu.DropDownItems.Insert(0, meshItem = Command("&Generate Mesh", (s, e) => GenerateMesh(), Keys.Control | Keys.G));

            showMenu.DropDownItems.Insert(0, Command("&Zoom to Fit", (s, e) => FitToView(), Keys.Control | Keys.D0));
            var grid = new ToolStripMenuItem("&Grid") { Checked = true, CheckOnClick = true };
            grid.CheckedChanged += (s, e) => { editTool.ShowGrid = grid.Checked; scene.Invalidate(); };
            showMenu.DropDownItems.Insert(1, grid);

            foreach (ResultType type in Enum.GetValues(typeof(ResultType)))
                showMenu.DropDownItems.Add(new ToolStripMenuItem("", null, OnShowResultClick) { Tag = type });

            var section = new ToolStripMenuItem("Save S&ection as CSV...", null, (s, e) => SaveSection());
            var nodes = new ToolStripMenuItem("Save &All Nodes as CSV...", null, (s, e) => SaveTable("nodes", w => CsvExport.Nodes(w, model, CultureInfo.CurrentCulture)));
            var times = new ToolStripMenuItem("Save &History of Selected Node as CSV...", null, (s, e) =>
                SaveTable($"node{editTool.Selection.First() + 1}", w => CsvExport.History(w, model, editTool.Selection.First(), CultureInfo.CurrentCulture)));
            resultsMenu.DropDownItems.AddRange(new ToolStripItem[] { new ToolStripSeparator(), section, nodes, times });
            resultsMenu.DropDownOpening += (s, e) =>
            {
                nodes.Enabled = model.HasResults;
                section.Enabled = model.HasResults && editTool.Section != null;
                times.Enabled = model.TimeSteps.Length > 1 && editTool.Selection.Count == 1;
            };

            statusStrip.Items.Insert(1, coordinateLabel);
        }

        private static ToolStripMenuItem Command(string text, EventHandler onClick, Keys shortcut)
            => new ToolStripMenuItem(text, null, onClick, shortcut);

        private void BuildToolbar()
        {
            var bar = toolBar = new ToolStrip
            {
                GripStyle = ToolStripGripStyle.Hidden, Renderer = new ThemeRenderer(), Padding = new Padding(6, 3, 6, 3)
            };

            Add("New", Icons.New, "New project: problem type and material (Ctrl+N)", NewFile);
            Add("Open", Icons.Open, "Open a model (Ctrl+O)", openMenuItem.PerformClick);
            Add("Save", Icons.Save, "Save the model (Ctrl+S)", () => Save(fileName));
            undoButton = Add("Undo", Icons.Undo, "Undo (Ctrl+Z)", editor.Undo);
            redoButton = Add("Redo", Icons.Redo, "Redo (Ctrl+Y)", editor.Redo);
            bar.Items.Add(new ToolStripSeparator());

            const string hole = " A shape inside another one is a hole, until Material gives it its own material. Shapes may share edges.";
            const string onEdge = " Point at an edge or corner and click.";
            modeButtons = new[]
            {
                ModeButton(EditMode.Select, "Select", "Click or drag a box to select nodes, drag nodes or outline points to move them.\nDouble-click an outline edge to select its nodes. Ctrl adds to the selection."),
                ModeButton(EditMode.Polygon, "Polygon", "Click the corners; click the first one, double-click or press Enter to close." + hole),
                ModeButton(EditMode.Rectangle, "Rectangle", "Click two opposite corners." + hole),
                ModeButton(EditMode.Circle, "Circle", "Click the center, then a point of the circle." + hole),
                ModeButton(EditMode.Material, "Material", "Click inside a shape, then set Own material in the panel on the right."),
                ModeButton(EditMode.Section, "Section", "Click two points to see the results along the line between them. Needs a finished analysis."),
                ModeButton(EditMode.Fixed, "Fixed", "Fix in both directions." + onEdge + " A second click removes it."),
                ModeButton(EditMode.FixX, "Fix X", "Roller: fix one direction only." + onEdge + " A second click removes it."),
                ModeButton(EditMode.FixY, "Fix Y", "Roller: fix one direction only." + onEdge + " A second click removes it."),
                ModeButton(EditMode.Move, "Move", "Support that moves the body by a given distance." + onEdge + " Leave a direction empty to keep it free."),
                ModeButton(EditMode.Temperature, "Temp.", "Temperature of an edge. Heat does not pass through edges without a temperature or air. Point at the edge and click. Remove it with Del in the list."),
                ModeButton(EditMode.Air, "Air", "Air, sun or a liquid beside an edge, which warms or cools it. Point at the edge and click. Remove it with Del in the list."),
                ModeButton(EditMode.Infinite, "Infinite", "The ground continues to infinity beyond the edge, instead of a support. Point at an edge opposite the load and click. A second click removes it."),
                ModeButton(EditMode.Force, "Force", "Total force, spread evenly over an edge, or on a corner." + onEdge),
                ModeButton(EditMode.Pressure, "Pressure", "Pressure at right angles to an edge. Point at the edge and click.")
            };
            bar.Items.AddRange(modeButtons.Take(4).ToArray());
            var snap = new ToolStripButton("Snap") { Checked = true, CheckOnClick = true, ToolTipText = "Snap to the grid" };
            snap.CheckedChanged += (s, e) => editTool.SnapToGrid = snap.Checked;
            bar.Items.Add(WithIcon(snap, Icons.Snap));
            bar.Items.Add(new ToolStripSeparator());
            bar.Items.AddRange(modeButtons.Skip(4).ToArray());
            bar.Items.Add(new ToolStripSeparator());

            bar.Items.Add(meshButton = WithIcon(new ToolStripButton("Mesh", null, (s, e) => GenerateMesh()) { ToolTipText = "Generate the mesh from the outlines (Ctrl+G)" }, Icons.Mesh));
            bar.Items.Add(runButton = WithIcon(new ToolStripButton("Run", null, (s, e) => analyseMenuItem.PerformClick()) { ToolTipText = "Run the analysis (F5)" }, size => Icons.Symbol(Icons.Run, size, Theme.Support)));
            bar.Items.Insert(bar.Items.Count - 2, WithIcon(new ToolStripButton("Curves", null, (s, e) => EditCurves(false)) { ToolTipText = "How loads and temperatures change with time" }, Icons.Curve));
            Add("Fit", Icons.Fit, "Zoom to fit (Ctrl+0)", () => FitToView());
            bar.Items.Add(new ToolStripSeparator());

            resultButton = new ToolStripDropDownButton
            {
                ToolTipText = "Displayed result", AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
                Overflow = ToolStripItemOverflow.Never // a small window hides other buttons first
            };
            meshButton.Overflow = runButton.Overflow = ToolStripItemOverflow.Never;
            foreach (ResultType type in Enum.GetValues(typeof(ResultType)))
                resultButton.DropDownItems.Add(new ToolStripMenuItem("", null, OnShowResultClick) { Tag = type });
            bar.Items.Add(resultButton);

            foreach (var button in bar.Items.OfType<ToolStripButton>()) button.TextImageRelation = TextImageRelation.ImageAboveText;

            Controls.Add(bar);
            Controls.SetChildIndex(bar, Controls.GetChildIndex(menuStrip)); // docks right below the menu

            ToolStripItem Add(string text, char symbol, string tip, Action run)
                => bar.Items[bar.Items.Add(WithIcon(new ToolStripButton(text, null, (s, e) => run()) { ToolTipText = tip }, size => Icons.Symbol(symbol, size)))];

            ToolStripButton ModeButton(EditMode mode, string text, string tip)
                => WithIcon(new ToolStripButton(text, null, (s, e) => PickTool(mode)) { Tag = mode, ToolTipText = tip }, size => Icons.Mode(mode, size));

            ToolStripButton WithIcon(ToolStripButton button, Func<int, Bitmap> draw)
            {
                icons.Add((button, draw));
                return button;
            }
        }

        // Windows Forms enlarges the panels when the display scaling changes, but not the bars.
        private void ScaleBars()
        {
            int size = LogicalToDeviceUnits(26);
            menuStrip.Font = statusStrip.Font = toolBar.Font = Font;
            toolBar.ImageScalingSize = new Size(size, size);
            foreach (var (item, draw) in icons)
            {
                var old = item.Image;
                item.Image = draw(size);
                old?.Dispose();
            }
            resultButton.Size = new Size(LogicalToDeviceUnits(165), LogicalToDeviceUnits(40));
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            ScaleBars();
        }

        // Support and force tools act on selected nodes at once; otherwise the next click picks the edge.
        private void PickTool(EditMode mode)
        {
            var nodes = editTool.Selection;
            if (nodes.Count == 0 || mode < EditMode.Fixed || mode is EditMode.Move or EditMode.Pressure or EditMode.Infinite or EditMode.Temperature or EditMode.Air)
            {
                SetMode(mode);
                return;
            }
            if (mode != EditMode.Force)
                editTool.Try(() => editor.Apply(m => m.SetSupport(nodes, mode != EditMode.FixY, mode != EditMode.FixX)));
            else if (AskLoad(new Condition(ConditionKind.Force, 0, 0, 0, 0, 0), true) is { } f)
                editTool.Try(() => editor.Apply(m => m.DistributeLoad(nodes, f.X, f.Y)));
        }

        /// <summary>Returns the names of the curves, or null if the user cancelled.</summary>
        private void EditYear()
        {
            if (Pavement.Of(model) == null || model.Layers.Length == 0)
            {
                MessageBox.Show(this, "This needs a pavement with at least one layer on the ground: File > Pavement..., or File > Examples > pavement-year.", "Climate and traffic", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dialog = new YearDialog(model, SaveTable))
                if (dialog.ShowDialog(this) == DialogResult.OK) editTool.Try(() => editor.Apply(m => m.Year = dialog.Year, keepResults: true));
        }

        private void EditVehicles()
        {
            if (Pavement.Of(model)?.Type != ProblemTypes.Axisymmetric || model.Layers.Length == 0)
            {
                MessageBox.Show(this, "This needs an axisymmetric pavement with at least one layer on the ground: File > Pavement..., or File > Examples > pavement-year.", "Vehicles", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            using (var dialog = new VehiclesDialog(model, SaveTable))
                if (dialog.ShowDialog(this) == DialogResult.OK) editTool.Try(() => editor.Apply(m => m.Traffic = dialog.Traffic, keepResults: true));
        }

        private void FitMaterial()
        {
            using (var dialog = new FitDialog(model))
                if (dialog.ShowDialog(this) == DialogResult.OK)
                    editTool.Try(() => editor.Apply(m =>
                    {
                        m.SetMaterial(dialog.MaterialIndex, dialog.Fit.Material);
                        m.ValidateMaterial();
                    }));
        }

        private string[] EditCurves(bool addOne)
        {
            if (CurvesDialog.Ask(this, model.Curves, addOne) is not { } curves) return null;
            editTool.Try(() => editor.Apply(m => m.SetCurves(curves)));
            return model.Curves.Select(c => c.Name).ToArray();
        }

        private Condition AskLoad(Condition c) => AskLoad(c, model.Contours.Length == 0);

        // Loads on single nodes cannot follow a curve.
        private Condition AskLoad(Condition c, bool onNodes)
        {
            bool ring = model.ProblemType == ProblemTypes.Axisymmetric;
            var (x, y) = Names.Axes(model);
            if (c.Kind == ConditionKind.Temperature)
                return Ask("Temperature", ("Temperature of the edge", c.X)) is { } t ? c with { X = t.Values[0], Y = 1, Curve = t.Curve } : null;
            if (c.Kind == ConditionKind.HeatExchange)
                return Ask("Air beside the edge", ("Temperature of the air", c.X), ("Heat per area, time and degree", c.Y)) is { } air ? c with { X = air.Values[0], Y = air.Values[1], Curve = air.Curve } : null;
            if (c.Kind == ConditionKind.Support)
            {
                if (Ask("Displacement (empty = free)", ("u" + x, c.X != 0 ? c.MoveX : double.NaN), ("u" + y, c.Y != 0 ? c.MoveY : double.NaN)) is not { } move) return null;
                double[] u = move.Values;
                c = c with { X = double.IsNaN(u[0]) ? 0 : 1, Y = double.IsNaN(u[1]) ? 0 : 1, MoveX = double.IsNaN(u[0]) ? 0 : u[0], MoveY = double.IsNaN(u[1]) ? 0 : u[1] };
                return c with { Curve = c.IsMoved ? move.Curve : 0 };
            }
            var load = c.Kind == ConditionKind.Pressure ? Ask("Pressure", ("Pressure (+ pushes)", c.X))
                : Ask(ring ? "Total force on the full ring" : "Total force", ("F" + x, c.X), ("F" + y, c.Y));
            return load is { } l ? c with { X = l.Values[0], Y = l.Values.Length > 1 ? l.Values[1] : 0, Curve = l.Curve } : null;

            (double[] Values, int Curve)? Ask(string title, params (string, double)[] fields)
            {
                if (onNodes && c.Kind != ConditionKind.Support) return ValueDialog.Ask(this, title, fields) is { } values ? (values, 0) : null;
                return ValueDialog.AskWithCurve(this, title, model.Curves.Select(k => k.Name).ToArray(), c.Curve, () => EditCurves(true), c.Kind == ConditionKind.Support,
                    c.Kind == ConditionKind.HeatExchange ? AskWeather : null, fields);
            }
        }

        private WeatherDialog weather; // keeps its entries

        // Adds the curve of a day to the model; the curve holds whole temperatures, so the air itself is 0.
        private (double[], string[])? AskWeather()
        {
            weather ??= new WeatherDialog();
            if (weather.ShowDialog(this) != DialogResult.OK) return null;
            var curve = weather.Curve;
            for (int i = 2; model.Curves.Any(c => c.Name == curve.Name); i++) curve = curve with { Name = $"{weather.Curve.Name} {i}" };
            bool isAdded = editTool.Try(() => editor.Apply(m =>
            {
                m.Curves = m.Curves.Append(curve).ToArray();
                if (weather.FollowsOneRound) (m.AnalysisTime, m.IsWarmedUp) = (curve.Period, true);
            }));
            return isAdded ? (new[] { 0, weather.Exchange }, model.Curves.Select(c => c.Name).ToArray()) : null;
        }

        private Condition SelectedCondition
            => conditionList.SelectedIndex >= 0 && conditionList.SelectedIndex < model.Conditions.Length ? model.Conditions[conditionList.SelectedIndex] : null;

        private void SetMode(EditMode mode)
        {
            editTool.Mode = mode;
            foreach (var button in modeButtons) button.Checked = (EditMode)button.Tag == mode;
            statusLabel.Text = modeButtons.First(b => b.Checked).ToolTipText.Replace('\n', ' ');
        }

        #region Commands

        private void GenerateMesh()
        {
            if (model.Contours.Length == 0)
            {
                statusLabel.Text = "Draw an outline first.";
                return;
            }
            Cursor = Cursors.WaitCursor;
            if (editTool.Try(() => editor.Apply(MeshGenerator.Generate)))
                statusLabel.Text = $"Mesh: {model.ElementsNo} elements, {model.NodesNo} nodes";
            Cursor = Cursors.Default;
        }

        private void OnViewportKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyData == Keys.Delete) editTool.DeleteSelection();
            else if (e.KeyData == Keys.Escape) SetMode(EditMode.Select);
            else if (e.KeyData == Keys.Enter) editTool.FinishPolygon();
            else if (e.KeyData == (Keys.Control | Keys.A)) editTool.SelectAll();
        }

        #endregion

        #region Files

        private void NewFile()
        {
            if (!ConfirmDiscard()) return;
            using (var dialog = new NewProjectDialog())
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                fileName = null;
                editTool.SetSection(null);
                editor.Open(dialog.Model);
            }
            FitToView();
        }

        // Changes the present model if it is a pavement, otherwise makes a new one.
        private void EditPavement()
        {
            var present = Pavement.Of(model);
            if (present == null && !ConfirmDiscard()) return;
            using (var dialog = new PavementDialog(present, present == null ? 1 : model.AsphaltLayers))
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                void Build(Model m)
                {
                    dialog.Pavement.ApplyTo(m);
                    m.AsphaltLayers = dialog.AsphaltLayers;
                }
                if (present == null)
                {
                    fileName = null;
                    editTool.SetSection(null);
                    editor.Open(new Model());
                }
                editTool.Try(() => editor.Apply(Build)); // an edit also when new, so that closing asks to save the table
                // the mesh goes far beyond the layers
                FitToView(Math.Max(8 * dialog.Pavement.Radius + dialog.Pavement.WheelSpacing, 1.5 * dialog.Pavement.Layers.SkipLast(1).Sum(l => l.Thickness)));
            }
        }

        private void OpenFile(string path, bool isExample = false)
        {
            string problem = null;
            Model loaded = null;
            try
            {
                loaded = Model.Load(File.OpenRead(path), ex => problem = ex.Message);
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                problem = ex.Message;
            }

            if (loaded == null)
            {
                MessageBox.Show(problem, "Load Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return;
            }
            fileName = isExample ? null : path; // saving must not change the example
            editTool.SetSection(null);
            editor.Open(loaded);
            FitToView();
            statusLabel.Text = "Ready";
        }

        private bool Save(string path)
        {
            if (path == null)
            {
                using (var dialog = new SaveFileDialog { Filter = FileFilter, DefaultExt = "fem", FileName = Path.GetFileName(fileName) })
                {
                    if (dialog.ShowDialog() != DialogResult.OK) return false;
                    path = dialog.FileName;
                }
            }

            if (!TryWrite(() => model.Save(path))) return false;
            fileName = path;
            editor.MarkSaved();
            statusLabel.Text = "Saved";
            return true;
        }

        // Tells the user if the file cannot be written.
        private static bool TryWrite(Action write)
        {
            try
            {
                write();
                return true;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                MessageBox.Show(ex.Message, "Save Error", MessageBoxButtons.OK, MessageBoxIcon.Error);
                return false;
            }
        }

        /// <summary>Offers to save unsaved changes. False means the user wants to stay.</summary>
        private bool ConfirmDiscard()
        {
            if (!editor.IsDirty) return true;
            var answer = MessageBox.Show("Save the changes to the model?", "FEMaster 2D", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
            return answer == DialogResult.No || (answer == DialogResult.Yes && Save(fileName));
        }

        #endregion

        private void OnSelectionChanged()
        {
            UpdateHistory();
            bool hasNodes = editTool.Selection.Count > 0;
            properties.Show(hasNodes ? new NodeProperties(editor, editTool)
                : editTool.SelectedContour < 0 ? new ModelProperties(editor)
                : model.Regions.Any(r => r.Contour == editTool.SelectedContour) ? new RegionProperties(editor, editTool.SelectedContour)
                : (object)new OutlineProperties(editor, editTool.SelectedContour));

            if (editTool.Selection.Count == 1 && model.HasResults)
            {
                int i = editTool.Selection.First();
                var (x, y) = Names.Axes(model);
                statusLabel.Text = $"Node {i + 1}   u{x}={model.Deformations[2 * i]:G4}   u{y}={model.Deformations[2 * i + 1]:G4}" +
                    $"   R{x}={model.Reactions[2 * i]:G4}   R{y}={model.Reactions[2 * i + 1]:G4}" +
                    (model.SlipAt(i) is { } slip ? $"   slip={slip:G4}" : "");
            }
            else if (meshEntity.SelectedElement >= 0) statusLabel.Text = DescribeElement(meshEntity.SelectedElement);
        }

        private string DescribeElement(int index)
        {
            var el = model.Elements[index];
            string info = $"Element {el.ElementNo}   Nodes: {el.Node1}, {el.Node2}, {el.Node3}";
            if (!model.HasResults) return info;

            foreach (var type in new[] { ResultType.SigmaX, ResultType.SigmaY, ResultType.TauXY, ResultType.SigmaZ, ResultType.VonMises, ResultType.PlasticStrain })
                if (type != ResultType.PlasticStrain || model.CornerPlastic != null)
                    info += $"   {Names.Of(type, model)} = {model.GetElementValue(type, index):G4}";
            return info;
        }

        private void UpdateUi()
        {
            undoItem.Enabled = editor.CanUndo;
            redoItem.Enabled = editor.CanRedo;
            undoButton.Enabled = editor.CanUndo;
            redoButton.Enabled = editor.CanRedo;
            meshButton.Enabled = meshItem.Enabled = model.Contours.Length > 0;
            refineMeshMenuItem.Enabled = model.ElementsNo > 0;
            runButton.Enabled = analyseMenuItem.Enabled = model.ElementsNo > 0 && !isAnalysing;
            showReportMenuItem.Enabled = model.HasResults;
            UpdateTime();
            UpdateNames();
            int selected = conditionList.SelectedIndex;
            conditionList.Items.Clear();
            conditionList.Items.AddRange(model.Conditions.Select(c => (object)Names.Of(c, model)).ToArray());
            if (selected < conditionList.Items.Count) conditionList.SelectedIndex = selected;
            conditionLabel.Text = "SUPPORTS AND LOADS ON OUTLINES\n" + (model.Conditions.Length > 0 ? "Double-click edits, Del removes" : "None yet: pick one above, then click an edge");
            editTool.SelectedCondition = SelectedCondition;
            Text = $"{(fileName == null ? "Untitled" : Path.GetFileName(fileName))}{(editor.IsDirty ? "*" : "")} - FEMaster 2D";
        }

        // Axisymmetric problems call the directions r and z.
        private void UpdateNames()
        {
            UpdateHistory();
            var names = Names.Results(model);
            resultButton.Text = names[(int)meshEntity.ShowResult];
            if (resultButton.DropDownItems[1].Text == names[1]) return;

            foreach (var item in showMenu.DropDownItems.OfType<ToolStripMenuItem>().Concat(resultButton.DropDownItems.OfType<ToolStripMenuItem>()))
                if (item.Tag is ResultType type) item.Text = names[(int)type];

            var (x, y) = Names.Axes(model);
            modeButtons.First(b => (EditMode)b.Tag == EditMode.FixX).Text = "Fix " + x;
            modeButtons.First(b => (EditMode)b.Tag == EditMode.FixY).Text = "Fix " + y;
        }
    }
}
