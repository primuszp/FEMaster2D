using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;
using FEMaster.Core;
using FEMaster.Form;
using FEMaster.Form.Controls;
using FEMaster.Form.Drawing;
using Xunit;
using Xunit.Abstractions;

namespace FEMaster.Tests
{
    public class EditorTests : IDisposable
    {
        private readonly ITestOutputHelper output;
        private readonly Viewport viewport = new Viewport { Size = new Size(1000, 800) };
        private readonly ModelEditor editor = new ModelEditor();
        private readonly MeshEntity mesh;
        private readonly EditTool tool;
        private readonly Scene scene;
        private string failure;

        public EditorTests(ITestOutputHelper output)
        {
            this.output = output;
            viewport.Show(100, 60, 5); // screen = (5x, 700 - 5y)
            mesh = new MeshEntity(editor.Model);
            tool = new EditTool(editor, mesh, viewport);
            tool.EditFailed += m => failure = m;
            scene = new Scene(viewport);
            scene.Attach(mesh);
            scene.Attach(tool);
        }

        public void Dispose()
        {
            mesh.Dispose();
            viewport.Dispose();
        }

        private MouseEventArgs At(double x, double y, int clicks = 1)
        {
            var p = Point.Round(viewport.WorldToScreen((x, y)));
            return new MouseEventArgs(MouseButtons.Left, clicks, p.X, p.Y, 0);
        }

        private void Click(double x, double y, int clicks = 1)
        {
            tool.OnMouseButtonDown(At(x, y, clicks));
            tool.OnMouseButtonUp(At(x, y, clicks));
        }

        private void Drag(double x0, double y0, double x1, double y1)
        {
            tool.OnMouseButtonDown(At(x0, y0));
            tool.OnMouseMove(At(x1, y1));
            tool.OnMouseButtonUp(At(x1, y1));
        }

        private Bitmap Paint()
        {
            var bitmap = new Bitmap(viewport.Width, viewport.Height);
            viewport.DrawToBitmap(bitmap, new Rectangle(Point.Empty, viewport.Size));
            return bitmap;
        }

        [Fact]
        public void DrawMeshSupportLoadSolve()
        {
            tool.Mode = EditMode.Rectangle;
            Click(0, 0); Click(100, 50);
            tool.Mode = EditMode.Circle;
            Click(50, 25); Click(60, 25);
            Assert.Equal(new[] { (0.0, 0.0), (100, 0), (100, 50), (0, 50) }, editor.Model.Contours[0]);
            Assert.Equal(32, editor.Model.Contours[1].Length);

            editor.Apply(MeshGenerator.Generate);
            Paint().Dispose();

            tool.Mode = EditMode.Select;
            Click(0, 22, clicks: 2);
            Assert.Equal(editor.Model.Nodes.Count(n => n.X == 0), tool.Selection.Count);
            editor.Apply(m => m.SetSupport(tool.Selection, true, true));
            Assert.NotEmpty(tool.Selection); // survives edits that keep the mesh

            Drag(98, -5, 103, 55);
            Assert.All(tool.Selection, i => Assert.Equal(100, editor.Model.Nodes[i].X));
            editor.Apply(m => m.DistributeLoad(tool.Selection, 0, -1000));
            editor.Model.Analyse();
            Assert.True(editor.Model.Deformations.Min() < 0);

            // dragging a corner re-meshes and keeps the supports
            Drag(100, 50, 120, 50);
            Assert.Equal((120.0, 50.0), editor.Model.Contours[0][2]);
            Assert.Equal(120, editor.Model.Nodes.Max(n => n.X));
            Assert.Equal(editor.Model.Nodes.Count(n => n.X == 0), editor.Model.SupportsNo);
            Assert.Empty(tool.Selection);
            Assert.Null(failure);
        }

        [Fact]
        public void PolygonClosesOnItsFirstPointAndBadShapesAreRefused()
        {
            tool.Mode = EditMode.Polygon;
            Click(0, 0); Click(40, 0); Click(40, 0, 2); Click(0, 40); Click(0, 0);
            Assert.Equal(new[] { (0.0, 0.0), (40, 0), (0, 40) }, editor.Model.Contours.Single());

            Click(10, -10); Click(20, 30); Click(30, 30); tool.FinishPolygon();
            Assert.Single(editor.Model.Contours);
            Assert.NotNull(failure);

            tool.Mode = EditMode.Select;
            Click(20, 0);
            Assert.Equal(0, tool.SelectedContour);
            tool.DeleteSelection();
            Assert.Empty(editor.Model.Contours);
            editor.Undo();
            Assert.Single(editor.Model.Contours);
        }

        [Fact]
        public void SupportsAndLoadsArePlacedByClickingEdges()
        {
            tool.Mode = EditMode.Rectangle;
            Click(0, 0); Click(100, 50);
            tool.Mode = EditMode.Circle;
            Click(50, 25); Click(60, 25);

            // works before there is a mesh
            tool.Mode = EditMode.Fixed;
            Click(0, 25);
            Assert.Equal(new Condition(ConditionKind.Support, 0, 3, 1, 1, 1), Assert.Single(editor.Model.Conditions));
            tool.Mode = EditMode.FixX;
            Click(0, 25); // replaces
            Assert.Equal((1.0, 0.0), (editor.Model.Conditions.Single().X, editor.Model.Conditions.Single().Y));
            Click(0, 25); // the same tool again removes
            Assert.Empty(editor.Model.Conditions);
            tool.Mode = EditMode.Fixed;
            Click(0, 25);

            tool.Mode = EditMode.Pressure;
            tool.AskLoad = c => c with { X = 5, Y = 0 };
            Click(50, 35); // the whole circle is one edge
            Assert.Contains(new Condition(ConditionKind.Pressure, 1, 0, 32, 5, 0), editor.Model.Conditions);
            tool.Mode = EditMode.Force;
            tool.AskLoad = c => null;
            Click(100, 25);
            Assert.Equal(2, editor.Model.Conditions.Length); // cancelled
            tool.AskLoad = c => c with { X = 0, Y = -100 };
            Click(100, 50); // corner
            Assert.Contains(new Condition(ConditionKind.Force, 0, 2, 0, 0, -100), editor.Model.Conditions);
            Assert.Null(failure);

            editor.Apply(MeshGenerator.Generate);
            editor.Model.Analyse();
            Assert.Equal(100, editor.Model.Reactions.Where((_, i) => i % 2 == 1).Sum(), 6);
            tool.OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, At(100, 25).X, At(100, 25).Y, 0));
            Paint().Dispose();

            Click(40, 5);
            Assert.NotNull(failure);
        }

        [Fact]
        public void ImportedMeshTakesConditionsOnItsNodes()
        {
            var m = CoreTests.Meshed(10, CoreTests.Rect(0, 0, 100, 50));
            m.Contours = Array.Empty<(double, double)[]>();
            m.IsMeshGenerated = false;
            editor.Open(m);
            tool.Mode = EditMode.Fixed;
            Click(0, 22);
            Assert.Equal(m.Nodes.Count(n => n.X == 0), editor.Model.SupportsNo);
            Click(0, 22);
            Assert.Equal(0, editor.Model.SupportsNo);
            Click(0, 22);
            tool.Mode = EditMode.Force;
            tool.AskLoad = c => c with { X = 0, Y = -100 };
            Click(100, 22);
            Assert.Empty(editor.Model.Conditions);
            Assert.Equal(-100, editor.Model.PointLoads.Sum(l => l.Fy), 9);
            editor.Model.Analyse();
            Paint().Dispose();
            Assert.Null(failure);
        }

        [Fact]
        public void DeletingNodesBeforeRepaintIsSafe()
        {
            editor.Open(CoreTests.Meshed(10, CoreTests.Rect(0, 0, 100, 50)));
            Paint().Dispose();
            tool.SelectAll();
            tool.DeleteSelection();
            Click(50, 25);
            Assert.Equal(0, editor.Model.NodesNo);
            Paint().Dispose();
        }

        [Fact]
        public void DeletingALooseNodeDropsTheSelection()
        {
            editor.Open(new Model { Nodes = new[] { new Node(1, 0, 0), new Node(2, 50, 0) } });
            Paint().Dispose();
            Click(50, 0);
            Assert.Equal(1, Assert.Single(tool.Selection));
            tool.DeleteSelection();
            Assert.Empty(tool.Selection);
        }

        [Fact]
        public void MaterialToolFillsAnOutline()
        {
            tool.Mode = EditMode.Rectangle;
            Click(0, 0); Click(100, 50);
            Click(0, 0); Click(40, 50); // shares three edges
            tool.Mode = EditMode.Material;
            Click(20, 25);
            Assert.Equal((1, (string)null), (tool.SelectedContour, failure));
            editor.SetRegion(1, new Material(5000, 0.3));
            Assert.Equal(1, tool.SelectedContour); // stays, so that the panel does
            Paint().Dispose();
            editor.Apply(MeshGenerator.Generate);
            using (var bitmap = Paint())
            {
                Color At2(double x) { var p = Point.Round(viewport.WorldToScreen((x, 25))); return bitmap.GetPixel(p.X, p.Y); }
                Assert.Contains(Enumerable.Range(0, 40).Select(i => At2(15 + i * 0.2).ToArgb()), c => c == Color.FromArgb(122, 92, 62).ToArgb());
                Assert.DoesNotContain(Enumerable.Range(0, 40).Select(i => At2(70 + i * 0.2).ToArgb()), c => c == Color.FromArgb(122, 92, 62).ToArgb());
            }

            // the edge between the materials takes no load, the rest of the outer edge does
            Condition asked = null;
            tool.AskLoad = c => asked = c with { X = 1 };
            tool.Mode = EditMode.Pressure;
            Click(40, 25);
            Assert.Null(asked);
            Assert.NotNull(failure);
            Click(100, 25);
            Assert.Equal((0, 1), (asked.Contour, asked.First));

            tool.Mode = EditMode.Material;
            Click(-20, 25);
            Assert.Equal(-1, tool.SelectedContour);
        }

        [Fact]
        public void SectionToolAndTables()
        {
            tool.Mode = EditMode.Rectangle;
            Click(0, 0); Click(100, 50);
            tool.Mode = EditMode.Section;
            int changes = 0;
            tool.SectionChanged += () => changes++;
            Click(50, 0);
            Click(50, 0); // not a line yet
            Assert.Null(tool.Section);
            Paint().Dispose();
            Click(50, 50);
            Assert.Equal(((50.0, 0.0), (50.0, 50.0)), tool.Section);
            Assert.Equal(1, changes);
            Paint().Dispose();
            Assert.False(editor.Model.Conditions.Any());

            editor.Apply(m =>
            {
                m.Layers = new[] { new Layer(25, 100, 0.3) { Relaxation = new[] { new PronyTerm(0.5, 1) } } };
                m.AnalysisTime = 2;
                m.Conditions = new[] { new Condition(ConditionKind.Support, 0, 0, 1, 1, 1), new Condition(ConditionKind.Pressure, 0, 2, 1, 3, 0) };
                MeshGenerator.Generate(m);
            });
            var m = editor.Model;
            m.Analyse();
            var runs = m.Section(tool.Section.Value.A, tool.Section.Value.B);

            // Hungarian settings have a decimal comma, English ones a point
            foreach (string name in new[] { "hu-HU", "en-US" })
            {
                var culture = System.Globalization.CultureInfo.GetCultureInfo(name);
                string separator = culture.TextInfo.ListSeparator;
                string[][] Table(Action<StringWriter> write)
                {
                    var text = new StringWriter();
                    write(text);
                    return text.ToString().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split(separator)).ToArray();
                }
                var section = Table(w => CsvExport.Section(w, m, runs, culture));
                Assert.Equal(runs.Single().Length + 1, section.Length);
                Assert.All(section, r => Assert.Equal(4 + 13, r.Length));
                Assert.Equal("layer 1", section[1][3]);
                Assert.Equal("project", section[^1][3]);
                int sy = Array.IndexOf(section[0], "σy");
                Assert.Equal(-3, double.Parse(section[^1][sy], culture), 0.3);

                var nodes = Table(w => CsvExport.Nodes(w, m, culture));
                Assert.Equal(1 + m.NodesNo + m.Nodes.Count(n => n.Y == 25), nodes.Length);
                int top = Array.FindIndex(m.Nodes, n => n.X == 100 && n.Y == 50);
                Assert.Equal(m.GetDeformationY(top), double.Parse(nodes.Single(r => r[0] == (top + 1).ToString())[Array.IndexOf(nodes[0], "uy")], culture));

                var history = Table(w => CsvExport.History(w, m, top, culture));
                Assert.Equal(1 + m.TimeSteps.Length, history.Length);
                Assert.Equal(2, double.Parse(history[^1][0], culture), 9);
                Assert.Equal(m.TimeSteps[^1].Deformations[top * 2 + 1], double.Parse(history[^1][Array.IndexOf(history[0], "uy")], culture));
            }
            Assert.Null(failure);
        }

        [Fact]
        public void ChartReadsJumpsAndGaps()
        {
            var line = new[] { (0.0, 1.0), (2.0, 3.0), (2.0, 5.0), (4.0, 5.0), (4.0, double.NaN), (6.0, 7.0), (8.0, 9.0) };
            Assert.Equal(new[] { 2.0 }, Chart.ValuesAt(line, 1));
            Assert.Equal(new[] { 3.0, 5.0 }, Chart.ValuesAt(line, 2));
            Assert.Empty(Chart.ValuesAt(line, 5));
            Assert.Equal(new[] { 8.0 }, Chart.ValuesAt(line, 7));
        }

        [Fact]
        public void MoveToolSetsAndChangesASupport()
        {
            tool.Mode = EditMode.Rectangle;
            Click(0, 0); Click(100, 50);
            tool.Mode = EditMode.Fixed;
            Click(50, 0);
            tool.Mode = EditMode.Move;
            Condition asked = null;
            tool.AskLoad = c => (asked = c) with { X = 0, Y = 1, MoveY = -2 };
            tool.OnMouseMove(new MouseEventArgs(MouseButtons.None, 0, At(50, 50).X, At(50, 50).Y, 0));
            Paint().Dispose(); // the hint for an edge without a support
            Click(50, 50);
            Assert.True(asked.IsEmpty);
            Assert.Equal(new Condition(ConditionKind.Support, 0, 2, 1, 0, 1) { MoveY = -2 }, editor.Model.Conditions.Last());
            Click(50, 0); // takes the place of the fixed support
            Assert.Equal((1.0, 1.0), (asked.X, asked.Y));
            Assert.Equal(2, editor.Model.Conditions.Length);
            tool.AskLoad = c => c with { X = 0, Y = 0, MoveY = 0 };
            Click(50, 0); // free again
            Assert.Single(editor.Model.Conditions);
            tool.Mode = EditMode.Infinite;
            Click(0, 25);
            tool.Mode = EditMode.Move;
            tool.AskLoad = c => (asked = c) with { X = 1, Y = 1 };
            Click(0, 25);
            Assert.Equal(ConditionKind.Support, asked.Kind);
            Assert.Null(failure);

            editor.Apply(MeshGenerator.Generate);
            editor.Model.Analyse();
            Paint().Dispose();
            var m = editor.Model;
            Assert.Equal(-2, m.GetDeformationY(Array.FindIndex(m.Nodes, n => n.X == 100 && n.Y == 50)));
            Assert.Null(failure);
        }

        [Fact]
        public void SlidingLayersAreDrawnApart()
        {
            tool.Mode = EditMode.Rectangle;
            Click(0, 0); Click(100, 50);
            editor.Apply(m =>
            {
                m.Layers = new[] { new Layer(25, 100, 0.3) { Bond = 0 } };
                m.Conditions = new[] { new Condition(ConditionKind.Support, 0, 0, 1, 1, 1), new Condition(ConditionKind.Support, 0, 3, 0, 1, 1), new Condition(ConditionKind.Force, 0, 1, 1, 9e6, 0) };
                MeshGenerator.Generate(m);
            });
            editor.Model.Analyse();
            mesh.AutoScaleDeformationZoom();
            Paint().Dispose();
            var m = editor.Model;
            Assert.Equal(m.EntriesNo, mesh.NodeScreen.Length);
            int right = Enumerable.Range(0, m.NodesNo).Single(i => m.Nodes[i].X == 100 && m.Nodes[i].Y == 25);
            int copy = m.NodesNo + Array.IndexOf(m.Split.Origins, right);
            double apart = (m.GetDeformationX(right) - m.GetDeformationX(copy)) * mesh.DeformationZoom * viewport.Zoom;
            Assert.True(Math.Abs(apart) > 1, $"{apart} pixels");
            Assert.Equal(apart, mesh.NodeScreen[right].X - mesh.NodeScreen[copy].X, 0.01);
            Assert.Equal(Math.Abs(m.GetDeformationX(right) - m.GetDeformationX(copy)), m.SlipAt(right).Value, 0.02 * m.SlipAt(right).Value);
            tool.SelectAll(); // the copies cannot be selected
            Assert.Equal(m.NodesNo, tool.Selection.Count);
            tool.Mode = EditMode.Select;
            Drag(-50, -50, 150, 100);
            Assert.True(tool.Selection.Max() < m.NodesNo);

            editor.Apply(x => x.Thickness = 2); // the results are gone, and the next drawing knows
            mesh.FindElement(new PointF(300, 300));
            Paint().Dispose();
            Assert.Equal(m.NodesNo, mesh.NodeScreen.Length);
        }

        [Fact]
        public void ViewKeepsItsCenterWhenResizedAndZoomsAtAnyModelSize()
        {
            viewport.Show(50, 25, 5);
            viewport.Height -= 150; // the bar with the times of the results appears
            Assert.Equal(new PointF(500, 325), viewport.WorldToScreen((50, 25)));

            viewport.Show(0.005, 0.005, 60000); // a part of 10 mm in meters
            var mouse = new Point(120, 90);
            var under = viewport.ScreenToWorld(mouse);
            foreach (double factor in new[] { 1.1, 0.9, 0.9 })
            {
                double before = viewport.Zoom;
                viewport.ZoomAt(mouse, factor);
                Assert.Equal(before * factor, viewport.Zoom, 1e-6);
                Assert.Equal(under.X, viewport.ScreenToWorld(mouse).X, 1e-12);
                Assert.Equal(under.Y, viewport.ScreenToWorld(mouse).Y, 1e-12);
            }
        }

        [Fact]
        public void ZoomingFarIntoLayersStaysFast()
        {
            var m = CoreTests.Meshed(500, CoreTests.Rect(0, 0, 3000, 3000));
            m.Layers = new[] { new Layer(1500, 100, 0.3, 0) };
            editor.Open(m);
            viewport.Show(1000, 1500, 0.2);
            for (int i = 0; i < 200; i++) viewport.ZoomAt(new Point(500, 400), 1.1);
            Assert.InRange(viewport.Zoom, 15000, 20000); // the closest the wheel gets
            var watch = Stopwatch.StartNew();
            Paint().Dispose();
            output.WriteLine($"{watch.ElapsedMilliseconds} ms");
            Assert.InRange(watch.ElapsedMilliseconds, 0, 1000);
        }

        [Fact]
        public void NeighbouringTrianglesLeaveNoGapOrOverlap()
        {
            using (var layer = new RasterLayer(50, 50))
            {
                int[] red = { Color.Red.ToArgb() };
                PointF a = new PointF(3.3f, 4.1f), b = new PointF(44.7f, 9.2f), c = new PointF(40.1f, 46.9f), d = new PointF(6.6f, 38.4f), m = new PointF(21.7f, 23.3f);
                int sum = 0;
                foreach (var (p, q) in new[] { (a, b), (b, c), (c, d), (d, a) })
                {
                    layer.Clear();
                    layer.FillTriangle(p, q, m, 0, 0, 0, red);
                    sum += Count(layer);
                }
                layer.Clear();
                foreach (var (p, q) in new[] { (a, b), (b, c), (c, d), (d, a) }) layer.FillTriangle(p, q, m, 0, 0, 0, red);
                Assert.Equal(sum, Count(layer));
                Assert.InRange(sum, 1300, 1450);

                // lines and triangles far outside must be clipped
                layer.DrawLine(new PointF(-1e6f, -1e6f), new PointF(1e6f, 1e6f), Color.White);
                layer.FillTriangle(new PointF(-1e7f, -1e7f), new PointF(1e7f, 0), new PointF(0, 1e7f), 0, 0, 0, red);
                Assert.Equal(2500, Count(layer));
            }

            static int Count(RasterLayer layer)
            {
                int n = 0;
                for (int y = 0; y < 50; y++) for (int x = 0; x < 50; x++) if (layer.Bitmap.GetPixel(x, y).A == 255) n++;
                return n;
            }
        }

        [Fact]
        public void LargeMeshIsPaintedOnceAndThenCopied()
        {
            var m = Model.Load(File.OpenRead(Path.Combine(AppContext.BaseDirectory, "Samples", "plhole.fem")), e => throw e);
            MeshRefiner.Refine(m);
            MeshRefiner.Refine(m);
            m.Analyse();
            editor.Open(m);
            mesh.ShowResult = ResultType.VonMises;
            double height = m.Nodes.Max(n => n.Y) - m.Nodes.Min(n => n.Y);
            viewport.Show(500 * height / 700, 400 * height / 700, 700 / height);

            Paint().Dispose();
            var watch = Stopwatch.StartNew();
            viewport.TranslateX += 1;
            Paint().Dispose();
            long full = watch.ElapsedMilliseconds;
            watch.Restart();
            Paint().Dispose();
            output.WriteLine($"{m.ElementsNo} elements: redraw {full} ms, repeat {watch.ElapsedMilliseconds} ms");
            Assert.True(watch.ElapsedMilliseconds < full);
        }
    }
}
