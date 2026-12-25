using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace FEMaster.Core
{
    // Reading and writing model files.
    public partial class Model
    {
        // Outline data lives in comment lines with this prefix, so older readers skip it.
        private const string Directive = "%!";

        /// <summary>Reads a model; on failure reports one error and returns null.</summary>
        public static Model Load(Stream stream, Action<Exception> error = null)
        {
            try
            {
                using (var reader = new StreamReader(stream))
                    return Read(reader);
            }
            catch (Exception exception)
            {
                error?.Invoke(exception);
                return null;
            }
        }

        private static Model Read(TextReader reader)
        {
            var model = new Model();
            var contours = new List<(double, double)[]>();
            var conditions = new List<string[]>();
            var layers = new List<Layer>();
            var regions = new List<Region>();
            var curves = new List<TimeCurve>();
            var details = new List<(int Material, Func<Material, Material> Edit)>();
            var lines = new Queue<(int No, string Text)>();
            int lineNo = 0;

            for (string line; (line = reader.ReadLine()) != null;)
            {
                lineNo++;
                line = line.Trim();
                if (line.StartsWith(Directive, StringComparison.Ordinal))
                    ReadDirective(line.Substring(Directive.Length));
                else if (line.Length > 0 && line[0] != '%')
                    lines.Enqueue((lineNo, line));
            }
            model.Contours = contours.ToArray();
            var project = new Material(0, 0);
            foreach (var (material, edit) in details)
            {
                int region = material - layers.Count - 1;
                if (material == 0) project = edit(project);
                else if (region < 0) layers[material - 1] = (Layer)edit(layers[material - 1]);
                else if (region < regions.Count) regions[region] = (Region)edit(regions[region]);
                else throw new InvalidDataException("Material data refers to a material that does not exist.");
            }
            if (project.Bond != null || project.Friction != null) throw new InvalidDataException("The project material has nothing above it to be bonded to.");
            model.ProjectMaterial = project;
            model.Layers = layers.ToArray();
            if (regions.Any(r => r.Contour >= contours.Count) || regions.Select(r => r.Contour).Distinct().Count() < regions.Count)
                throw new InvalidDataException("A material refers to an outline that does not exist or has one already.");
            model.Regions = regions.ToArray();
            model.Curves = curves.ToArray();
            foreach (var curve in curves) curve.Validate();
            model.Conditions = conditions.Select(c => ReadCondition(c, contours, curves.Count)).ToArray();

            var header = Next(7);
            int nodes = Count(header[0]), elements = Count(header[1]), loads = Count(header[2]), supports = Count(header[3]);
            model.YoungModulus = Number(header[4]);
            model.PoissonRatio = Number(header[5]);
            model.Thickness = Number(header[6]);
            if (header.Length > 7) model.ProblemType = (ProblemTypes)Integer(header[7]);
            if (!Enum.IsDefined(model.ProblemType)) throw new InvalidDataException("Unknown problem type.");

            if (contours.Count == 0 && (nodes == 0 || elements == 0))
                throw new InvalidDataException("The model file has no nodes or no elements.");

            // Files refer to nodes by number; inside the program number = index + 1.
            var index = new Dictionary<int, int>();
            model.Nodes = ReadItems(nodes, 3, (f, i) =>
            {
                index.Add(Integer(f[0]), i + 1);
                return new Node(i + 1, Number(f[1]), Number(f[2]));
            });
            int NodeNo(string text) => index.TryGetValue(Integer(text), out int no)
                ? no : throw new InvalidDataException($"node {text.Trim()} does not exist");

            model.Elements = ReadItems(elements, 4, (f, i) =>
                new TriangleElement(Integer(f[0]), NodeNo(f[1]), NodeNo(f[2]), NodeNo(f[3])));
            model.PointLoads = ReadItems(loads, 4, (f, i) =>
                new PointLoad(Integer(f[0]), NodeNo(f[1]), Number(f[2]), Number(f[3])));
            model.Supports = ReadItems(supports, 4, (f, i) =>
                new Support(Integer(f[0]), NodeNo(f[1]), Integer(f[2]), Integer(f[3])));
            return model;

            T[] ReadItems<T>(int count, int fields, Func<string[], int, T> create)
            {
                if (count > lines.Count) throw new InvalidDataException("The model file is incomplete.");
                var items = new T[count];
                for (int i = 0; i < count; i++)
                {
                    int no = lines.Peek().No;
                    try
                    {
                        items[i] = create(Next(fields), i);
                    }
                    catch (Exception exception)
                    {
                        throw new InvalidDataException($"Line {no}: {exception.Message}", exception);
                    }
                }
                return items;
            }

            string[] Next(int fields)
            {
                if (lines.Count == 0) throw new InvalidDataException("The model file is incomplete.");
                var parts = lines.Dequeue().Text.Split(',');
                return parts.Length >= fields ? parts : throw new InvalidDataException($"{fields} values expected.");
            }

            void ReadDirective(string text)
            {
                var parts = text.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 3 && parts[0] == "mesh")
                {
                    model.MeshSize = Number(parts[1]);
                    model.IsMeshGenerated = parts[2] == "1";
                }
                else if (parts.Length == 2 && parts[0] == "growth") model.MeshGrowth = Number(parts[1]);
                else if (parts.Length == 2 && parts[0] == "asphalt") model.AsphaltLayers = Count(parts[1]);
                else if (parts.Length == 2 && parts[0] == "wheels") model.WheelSpacing = Number(parts[1]);
                else if (parts.Length == 2 && parts[0] == "temperature") model.InitialTemperature = Number(parts[1]);
                else if (parts.Length == 1 && parts[0] == "warmedup") model.IsWarmedUp = true;
                else if (parts.Length == 8 && parts[0] == "thermal")
                {
                    var values = new Thermal(Number(parts[2]), Number(parts[3]), Number(parts[4]), Number(parts[5]), Number(parts[6]), Number(parts[7]));
                    details.Add((Count(parts[1]), m => m with { Thermal = values }));
                }
                else if (parts.Length == 3 && parts[0] == "time")
                {
                    model.AnalysisTime = Number(parts[1]);
                    model.LoadDuration = Number(parts[2]);
                }
                else if (parts.Length >= 4 && parts.Length % 2 == 0 && parts[0] == "relaxation")
                {
                    var terms = Enumerable.Range(1, parts.Length / 2 - 1).Select(i => new PronyTerm(Number(parts[2 * i]), Number(parts[2 * i + 1]))).ToArray();
                    details.Add((Count(parts[1]), m => m with { Relaxation = terms }));
                }
                else if (parts.Length == 5 && parts[0] == "fatigue")
                {
                    model.AsphaltFatigue = new FatigueLaw(Number(parts[1]), Number(parts[2]));
                    model.SubgradeFatigue = new FatigueLaw(Number(parts[3]), Number(parts[4]));
                }
                else if (parts[0] == "year" && parts.Length > 57 && parts.Length == 57 + Count(parts[8]))
                {
                    var values = parts.Skip(9).Select(Number).ToArray();
                    double Of(int i) => Number(parts[i]);
                    model.Year = new PavementYear(values.Take(48).Chunk(4).Select(m => new PavementMonth(m[0], m[1], m[2], m[3])).ToArray(), values.Skip(48).ToArray(), Of(1), Of(2), Of(3), Of(4), Of(5), Of(6), Of(7));
                }
                else if (parts.Length == 3 && parts[0] == "vehicles") model.Traffic = new VehicleTraffic(Array.Empty<Vehicle>(), Number(parts[1]), Number(parts[2]));
                else if (parts.Length > 5 && parts[0] == "vehicles")
                    model.Traffic = new VehicleTraffic(Array.Empty<Vehicle>(), Number(parts[1]), Number(parts[2])) { RutExponent = Number(parts[3]), RutLimit = Number(parts[4]), Shares = parts.Skip(5).Select(Number).ToArray() };
                else if (parts[0] == "vehicle" && model.Traffic != null && Array.IndexOf(parts, "name") is >= 6 and var end && end % 3 == 0)
                {
                    var axles = parts.Take(end).Skip(3).Select(Number).Chunk(3).Select(a => new Axle(a[0], a[1], a[2])).ToArray();
                    model.Traffic = model.Traffic with { Vehicles = model.Traffic.Vehicles.Append(new Vehicle(string.Join(" ", parts.Skip(end + 1)), Number(parts[1]), Number(parts[2]), axles)).ToArray() };
                }
                else if (parts[0] == "curve" && Array.IndexOf(parts, "name") is >= 4 and var name && name % 2 == 0)
                {
                    curves.Add(new TimeCurve(string.Join(" ", parts.Skip(name + 1)), Number(parts[1]), Enumerable.Range(1, name / 2 - 1)
                        .Select(i => (Number(parts[2 * i]), Number(parts[2 * i + 1]))).ToArray()));
                }
                else if (parts.Length == 1 && parts[0] == "quadratic") model.QuadraticElements = true;
                else if (parts.Length is 7 or 8 or 10 && parts[0] == "condition") conditions.Add(parts);
                else if (parts.Length == 5 && parts[0] == "layer")
                    layers.Add(new Layer(Number(parts[1]), Number(parts[2]), Number(parts[3]), Number(parts[4])));
                else if (parts.Length == 3 && parts[0] is "bond" or "friction" or "gap" or "density")
                {
                    double value = Number(parts[2]);
                    details.Add((Count(parts[1]), m => parts[0] switch { "bond" => m with { Bond = value }, "friction" => m with { Friction = value }, "gap" => m with { Gap = value }, _ => m with { Density = value } }));
                }
                else if (parts.Length is >= 7 and <= 9 && parts[0] == "yield")
                {
                    var values = new Plasticity(Number(parts[2]), Number(parts[3]), Number(parts[4]), Number(parts[5]), Number(parts[6]), parts.Length > 7 ? Number(parts[7]) : 0, parts.Length > 8 ? Number(parts[8]) : 0);
                    details.Add((Count(parts[1]), m => m with { Plasticity = values }));
                }
                else if (parts.Length == 3 && parts[0] == "body") (model.Gravity, model.Rotation) = (Number(parts[1]), Number(parts[2]));
                else if (parts.Length == 5 && parts[0] == "region")
                    regions.Add(new Region(Count(parts[1]), Number(parts[2]), Number(parts[3]), Number(parts[4])));
                else if (parts.Length >= 7 && parts.Length % 2 == 1 && parts[0] == "contour")
                {
                    contours.Add(Enumerable.Range(0, parts.Length / 2)
                        .Select(i => (Number(parts[2 * i + 1]), Number(parts[2 * i + 2]))).ToArray());
                }
            }
        }

        private static int Integer(string text) => int.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);

        private static int Count(string text)
        {
            int count = Integer(text);
            return count >= 0 ? count : throw new InvalidDataException("Negative item count.");
        }

        private static double Number(string text)
        {
            double value = double.Parse(text, NumberStyles.Float, CultureInfo.InvariantCulture);
            return double.IsFinite(value) ? value : throw new InvalidDataException($"'{text}' is not a finite number.");
        }

        public void Save(string path)
        {
            // Write aside first, so a failed save cannot destroy the existing file.
            string temporary = path + ".tmp";
            using (var writer = new StreamWriter(temporary))
                Write(writer);
            File.Move(temporary, path, true);
        }

        public void Write(TextWriter writer)
        {
            void Line(FormattableString text) => writer.WriteLine(FormattableString.Invariant(text));

            writer.WriteLine("%nodes, elements, point loads, supports, E, Nu, Thk, problem type (0 plane stress, 1 plane strain, 2 axisymmetric)");
            Line($"{NodesNo}, {ElementsNo}, {LoadsNo}, {SupportsNo}, {YoungModulus:R}, {PoissonRatio:R}, {Thickness:R}, {(int)ProblemType}");
            Line($"{Directive}mesh {MeshSize:R} {(IsMeshGenerated ? 1 : 0)}");
            if (MeshGrowth != 0) Line($"{Directive}growth {MeshGrowth:R}");
            if (AsphaltLayers != 1) Line($"{Directive}asphalt {AsphaltLayers}");
            if (QuadraticElements) writer.WriteLine(Directive + "quadratic");
            if (AsphaltFatigue != default || SubgradeFatigue != default)
                Line($"{Directive}fatigue {AsphaltFatigue.K1:R} {AsphaltFatigue.K2:R} {SubgradeFatigue.K1:R} {SubgradeFatigue.K2:R}");
            if (Year is { } year)
                writer.WriteLine($"{Directive}year " + string.Join(" ", new[] { year.HottestHour, year.Speed, year.Growth, year.FatigueTemperature, year.FatigueStiffness, year.RutExponent, year.RutLimit, year.Traffic.Length }
                    .Concat(year.Months.SelectMany(m => new[] { m.Temperature, m.Swing, m.Wheels, m.Ground })).Concat(year.Traffic).Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
            if (Traffic is { } traffic)
            {
                writer.WriteLine($"{Directive}vehicles " + string.Join(" ", new[] { traffic.FatigueTemperature, traffic.FatigueStiffness, traffic.RutExponent, traffic.RutLimit }.Concat(traffic.Shares).Select(v => v.ToString("R", CultureInfo.InvariantCulture))));
                foreach (var v in traffic.Vehicles)
                    writer.WriteLine(FormattableString.Invariant($"{Directive}vehicle {v.PerDay:R} {v.Speed:R} ")
                        + string.Join(" ", v.Axles.Select(a => FormattableString.Invariant($"{a.Position:R} {a.Load:R} {a.Twin:R}"))) + " name " + v.Name.ReplaceLineEndings(" "));
            }
            if (WheelSpacing != 0) Line($"{Directive}wheels {WheelSpacing:R}");
            foreach (var l in Layers)
                Line($"{Directive}layer {l.Top:R} {l.YoungModulus:R} {l.PoissonRatio:R} {l.MeshSize:R}");
            foreach (var r in Regions)
                Line($"{Directive}region {r.Contour} {r.YoungModulus:R} {r.PoissonRatio:R} {r.MeshSize:R}");
            if (AnalysisTime != 0 || LoadDuration != 0) Line($"{Directive}time {AnalysisTime:R} {LoadDuration:R}");
            if (InitialTemperature != 0) Line($"{Directive}temperature {InitialTemperature:R}");
            if (IsWarmedUp) writer.WriteLine(Directive + "warmedup");
            int material = 0; // 0 = project, then the layers from the top down, then the regions
            foreach (var t in Materials.Select(m => m.Thermal))
            {
                if (t != default) Line($"{Directive}thermal {material} {t.Conductivity:R} {t.Capacity:R} {t.Expansion:R} {t.C1:R} {t.C2:R} {t.Reference:R}");
                material++;
            }
            if (Gravity != 0 || Rotation != 0) Line($"{Directive}body {Gravity:R} {Rotation:R}");
            material = 0;
            foreach (var m in Materials)
            {
                if (m.Bond != null) Line($"{Directive}bond {material} {m.Bond:R}");
                if (m.Friction != null) Line($"{Directive}friction {material} {m.Friction:R}");
                if (m.Gap != 0) Line($"{Directive}gap {material} {m.Gap:R}");
                if (m.Density != 0) Line($"{Directive}density {material} {m.Density:R}");
                if (m.Plasticity is var p && p != default) Line($"{Directive}yield {material} {p.YieldStress:R} {p.Hardening:R} {p.Cohesion:R} {p.Friction:R} {p.Dilation:R} {p.Viscosity:R} {p.Softening:R}");
                material++;
            }
            material = 0;
            foreach (var terms in Materials.Select(m => m.Relaxation))
            {
                if (terms.Length > 0)
                    writer.WriteLine($"{Directive}relaxation {material} " + string.Join(" ", terms.Select(t => FormattableString.Invariant($"{t.Share:R} {t.Time:R}"))));
                material++;
            }
            foreach (var contour in Contours)
                writer.WriteLine(Directive + "contour " + string.Join(" ", contour.Select(p => FormattableString.Invariant($"{p.X:R} {p.Y:R}"))));

            foreach (var c in Curves)
                writer.WriteLine($"{Directive}curve {FormattableString.Invariant($"{c.Period:R}")} "
                    + string.Join(" ", c.Points.Select(p => FormattableString.Invariant($"{p.Time:R} {p.Factor:R}"))) + " name " + c.Name.ReplaceLineEndings(" "));
            foreach (var c in Conditions)
                writer.WriteLine(FormattableString.Invariant($"{Directive}condition {c.Kind} {c.Contour} {c.First} {c.Count} {c.X:R} {c.Y:R}")
                    + (c.IsMoved ? FormattableString.Invariant($" {c.Curve} {c.MoveX:R} {c.MoveY:R}") : c.Curve > 0 ? " " + c.Curve : ""));

            writer.WriteLine("\n%node number, x, y");
            foreach (var n in Nodes) Line($"{n.NodeNo}, {n.X:R}, {n.Y:R}");
            writer.WriteLine("\n%element number, n1, n2, n3");
            foreach (var e in Elements) Line($"{e.ElementNo}, {e.Node1}, {e.Node2}, {e.Node3}");
            writer.WriteLine("\n%load number, node, fx, fy");
            foreach (var l in PointLoads) Line($"{l.LoadNo}, {l.NodeNo}, {l.Fx:R}, {l.Fy:R}");
            writer.WriteLine("\n%support number, node, restraint x, restraint y");
            foreach (var s in Supports) Line($"{s.SupportNo}, {s.NodeNo}, {s.RestraintX}, {s.RestraintY}");
        }
    }
}
