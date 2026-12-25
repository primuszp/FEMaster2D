using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    // Materials that yield and borders that open or slip. The load then grows in steps, and every step is solved with Newton's method.
    public partial class Model
    {
        /// <summary>What stopped the analysis before the whole load was on; null if the body carries it.</summary>
        public string Failure { get; private set; }

        // Has forces that do not just grow with the displacements, and a state that it keeps.
        private abstract class SteppedPart : Part
        {
            public readonly double[] Forces; // what the elastic forces are too large by
            public readonly double[] Tangent, Symmetric;
            public double Scale = 1; // what its stiffness is multiplied by in this step
            public bool Yields; // or opens, or slips: it is not elastic at the moment
            public bool IsOnPath; // the end depends on the way there
            public double Drag; // resists every move away from From, as a share of the elastic stiffness
            public double[] From;

            protected SteppedPart(int[] nodes, int material) : base(nodes, material, new double[nodes.Length * nodes.Length * 4], null)
                => (Tangent, Symmetric, Forces) = (new double[Stiffness.Length], new double[Stiffness.Length], new double[nodes.Length * 2]);

            /// <summary>Forces and stiffness for these displacements, at this share of the step.</summary>
            public void Try(double[] u, double share)
            {
                Array.Clear(Forces);
                Array.Clear(Tangent);
                Array.Clear(Symmetric);
                Yields = IsOnPath = false;
                Find(u, share);
                int n = Nodes.Length * 2;
                if (Drag > 0)
                {
                    for (int r = 0; r < n; r++)
                        for (int c = 0; c < n; c++)
                        {
                            int i = Nodes[c / 2] * 2 + c % 2;
                            Forces[r] -= Drag * Stiffness[r * n + c] * (u[i] - From[i]);
                        }
                    for (int i = 0; i < Tangent.Length; i++)
                    {
                        Tangent[i] += Drag * Stiffness[i];
                        Symmetric[i] += Drag * Stiffness[i];
                    }
                }
                if (Scale != 1) for (int i = 0; i < n; i++) Forces[i] *= Scale; // the matrices are scaled by the solver
                // keeps the matrix away from 0 where everything yields; it only leads the solver
                for (int i = 0; i < Symmetric.Length; i++) Symmetric[i] += 1e-4 * (Stiffness[i] - Symmetric[i]);
            }

            protected abstract void Find(double[] u, double share);

            /// <summary>What was tried last becomes the state.</summary>
            public abstract void Keep();

            public abstract double[][] State { get; }

            /// <summary>Sum of the squares of the forces inside.</summary>
            public abstract double Size { get; }

            /// <summary>Sum of the squares of the numbers that these forces are a small difference of.</summary>
            public virtual double Rounded => 0;
        }

        // Two nodes at the same place on both sides of a border, once for each edge that ends there.
        private sealed class ContactPart : SteppedPart
        {
            /// <param name="Nx">Across the border, from the first node to the second.</param>
            public readonly record struct Face(double Nx, double Ny, double Stiffness, double Friction, double Gap);

            private readonly Face[] faces;
            private readonly double[] slip, next; // where each face sticks: kept, and tried
            private readonly double[] apart, nextApart; // how far each face is open
            private readonly int[] sides; // the way each face slipped when last tried
            private double size, rounding;

            public bool IsFitted; // overlaps grow during the first step, and then stay

            public bool HasOpenGap { get; private set; }

            public bool MayTurn, HasTurned; // from slipping one way to slipping the other way

            public bool HasOverlap => faces.Any(f => f.Gap < 0);

            public ContactPart(int one, int two, int material, List<Face> found) : base(new[] { one, two }, material)
            {
                faces = found.GroupBy(f => (Math.Round(f.Nx, 9), Math.Round(f.Ny, 9), f.Friction, f.Gap)).Select(g => g.First() with { Stiffness = g.Sum(f => f.Stiffness) }).ToArray();
                (slip, next, apart, nextApart) = (new double[faces.Length], new double[faces.Length], new double[faces.Length], new double[faces.Length]);
                sides = new int[faces.Length];
                for (int i = 0; i < faces.Length; i++) apart[i] = Math.Max(faces[i].Gap, 0);
                foreach (var f in faces)
                {
                    Add(Stiffness, f.Nx, f.Ny, f.Nx, f.Ny, f.Stiffness);
                    if (f.Friction > 0) Add(Stiffness, -f.Ny, f.Nx, -f.Ny, f.Nx, f.Stiffness);
                }
            }

            // Force along (ax, ay) for a move along (bx, by).
            private static void Add(double[] matrix, double ax, double ay, double bx, double by, double stiffness)
            {
                Span<double> a = stackalloc double[] { -ax, -ay, ax, ay }, b = stackalloc double[] { -bx, -by, bx, by };
                for (int r = 0; r < 4; r++)
                    for (int c = 0; c < 4; c++) matrix[r * 4 + c] += stiffness * a[r] * b[c];
            }

            protected override void Find(double[] u, double share)
            {
                double x = u[Nodes[1] * 2] - u[Nodes[0] * 2], y = u[Nodes[1] * 2 + 1] - u[Nodes[0] * 2 + 1];
                double most = Nodes.Max(n => Math.Abs(u[n * 2]) + Math.Abs(u[n * 2 + 1]));
                size = rounding = 0;
                HasOpenGap = HasTurned = false;
                for (int i = 0; i < faces.Length; i++)
                {
                    var f = faces[i];
                    double opening = x * f.Nx + y * f.Ny, gap = opening + (IsFitted || f.Gap > 0 ? f.Gap : share * f.Gap), along = y * f.Nx - x * f.Ny, elastic = f.Friction > 0 ? f.Stiffness : 0;
                    // a face that was open sticks from where it touches, on a straight way
                    double way = apart[i] - gap, stuck = apart[i] > 0 && gap <= 0 ? -gap / way : 1;
                    double normal = f.Stiffness * gap, shear = elastic * stuck * (along - slip[i]);
                    next[i] = along - stuck * (along - slip[i]);
                    nextApart[i] = Math.Max(gap, 0);
                    int side = 0;
                    if (gap > 0)
                    {
                        (normal, shear, next[i]) = (0, 0, along);
                        Yields = true;
                        HasOpenGap |= f.Gap > 0;
                    }
                    else
                    {
                        Add(Tangent, f.Nx, f.Ny, f.Nx, f.Ny, f.Stiffness);
                        Add(Symmetric, f.Nx, f.Ny, f.Nx, f.Ny, f.Stiffness);
                        double limit = -f.Friction * normal;
                        side = Math.Abs(shear) > limit ? Math.Sign(shear) : 0;
                        if (MayTurn && side * sides[i] < 0)
                        {
                            // it would slip to and fro for ever: the answer is between, so it is held for one try
                            side = 0;
                            HasTurned = Yields = true;
                        }
                        if (side != 0)
                        {
                            shear = side * limit;
                            next[i] = along - shear / elastic;
                            Yields = IsOnPath = true;
                            Add(Tangent, -f.Ny, f.Nx, f.Nx, f.Ny, -side * f.Friction * f.Stiffness);
                        }
                        else if (elastic > 0)
                        {
                            Add(Tangent, -f.Ny, f.Nx, -f.Ny, f.Nx, elastic * stuck);
                            Add(Symmetric, -f.Ny, f.Nx, -f.Ny, f.Nx, elastic * stuck);
                            if (stuck < 1)
                            {
                                Add(Tangent, -f.Ny, f.Nx, f.Nx, f.Ny, -elastic * (along - slip[i]) * apart[i] / (way * way));
                                Yields = true;
                            }
                        }
                    }
                    sides[i] = side;
                    size += 2 * (normal * normal + shear * shear);
                    if (gap <= 0) rounding += 2 * f.Stiffness * f.Stiffness * most * most;
                    // the elastic forces less the true ones
                    double tooMuch = f.Stiffness * opening - normal, tooMuchAlong = elastic * along - shear;
                    double fx = tooMuch * f.Nx - tooMuchAlong * f.Ny, fy = tooMuch * f.Ny + tooMuchAlong * f.Nx;
                    Forces[0] -= fx;
                    Forces[1] -= fy;
                    Forces[2] += fx;
                    Forces[3] += fy;
                }
            }

            public override void Keep()
            {
                next.CopyTo(slip, 0);
                nextApart.CopyTo(apart, 0);
            }

            public override double[][] State => new[] { slip, apart };

            public override double Size => size;

            public override double Rounded => rounding;
        }

        private sealed class YieldPoint
        {
            public int Element;
            public (double P, double Q, double R) At; // area coordinates in the element
            public double[] B; // strain for the displacements of the part, 4 rows
            public double Volume, FreeBefore, Free;
            public readonly double[] Plastic = new double[5], Next = new double[5]; // strain and its accumulated length: at the last solved load, and tried
            public readonly double[] Stress = new double[4], Strain = new double[4];

            // Relaxation: the stress is the elastic one for Scale x the elastic strain, plus that for the strains of the past.
            public double[][] Memory; // one strain for each term
            public readonly double[] PastBefore = new double[4], Past = new double[4]; // divided by Scale, at the start and at the end of a step

            private double Lasting(int i) => Strain[i] - Plastic[i] - (i == 2 ? 0 : FreeBefore);

            /// <param name="fades">What is left of each term after the step.</param>
            /// <param name="felt">Share of the stiffness of each term that a change during the step still has at its end.</param>
            public void StartStep(double held, double[] fades, double[] felt, double scale)
            {
                for (int i = 0; i < 4; i++)
                {
                    double strain = Lasting(i);
                    (PastBefore[i], Past[i]) = ((held / scale - 1) * strain, 0);
                    for (int k = 0; k < Memory.Length; k++)
                    {
                        PastBefore[i] += Memory[k][i] / scale;
                        Past[i] += (Memory[k][i] = fades[k] * Memory[k][i] - felt[k] * strain) / scale;
                    }
                }
            }

            public void EndStep(double[] felt)
            {
                for (int k = 0; k < Memory.Length; k++)
                    for (int i = 0; i < 4; i++) Memory[k][i] += felt[k] * Lasting(i);
            }
        }

        // An element whose material yields. Neighbours with constant strain share one change of volume (F-bar patch):
        // on their own they could hardly yield without changing their volume, and would be far too strong.
        private sealed class YieldingPart : SteppedPart
        {
            public readonly YieldPoint[] Points;
            public readonly YieldLaw Law;
            public double Viscosity, Duration, Weaker = 1; // of this step
            private readonly double[] done = new double[1]; // share of the step up to the last solved load
            private double tried;
            public YieldingPart(int[] nodes, int material, YieldPoint[] points, YieldLaw law) : base(nodes, material)
            {
                (Points, Law) = (points, law);
                foreach (var point in points) AddStiffness(Stiffness, point, law.Elastic);
            }

            private void AddStiffness(double[] matrix, YieldPoint point, ReadOnlySpan<double> d)
            {
                int n = Nodes.Length * 2;
                Span<double> db = stackalloc double[4];
                for (int c = 0; c < n; c++)
                {
                    for (int i = 0; i < 4; i++)
                    {
                        db[i] = 0;
                        for (int j = 0; j < 4; j++) db[i] += d[i * 4 + j] * point.B[j * n + c];
                    }
                    for (int r = 0; r < n; r++)
                        for (int i = 0; i < 4; i++) matrix[r * n + c] += point.Volume * point.B[i * n + r] * db[i];
                }
            }

            protected override void Find(double[] u, double share)
            {
                int n = Nodes.Length * 2;
                double time = (share - done[0]) * Duration;
                tried = share;
                // the limit is in terms of sqrt(J2) = von Mises stress / sqrt(3), the flow is sqrt(3) x the plastic strain
                var law = Law with { Left = Scale, Weaker = Weaker, Resistance = Viscosity == 0 ? 0 : Viscosity / (3 * time * Scale) };
                Span<double> strain = stackalloc double[4], past = stackalloc double[4], tangent = stackalloc double[16], symmetric = stackalloc double[16];
                foreach (var point in Points)
                {
                    strain.Clear();
                    for (int i = 0; i < 4; i++)
                        for (int c = 0; c < n; c++) strain[i] += point.B[i * n + c] * u[Nodes[c / 2] * 2 + c % 2];
                    strain.CopyTo(point.Strain);
                    double free = point.FreeBefore + share * (point.Free - point.FreeBefore);
                    for (int i = 0; i < 4; i++) strain[i] += past[i] = point.PastBefore[i] + share * (point.Past[i] - point.PastBefore[i]) - (i == 2 ? 0 : free);
                    point.Plastic.CopyTo(point.Next, 0);
                    Yields |= law.Stress(strain, point.Next, point.Stress, tangent, symmetric);
                    for (int i = 0; i < 4; i++)
                    {
                        double less = -point.Stress[i];
                        for (int j = 0; j < 4; j++) less += Law.Elastic[i * 4 + j] * point.Strain[j];
                        for (int c = 0; c < n; c++) Forces[c] += point.Volume * point.B[i * n + c] * less;
                    }
                    AddStiffness(Tangent, point, tangent);
                    AddStiffness(Symmetric, point, symmetric);
                    point.Strain[3] = strain[3] - past[3];
                    for (int i = 0; i < 4; i++) point.Stress[i] *= Scale;
                }
                IsOnPath = Yields;
            }

            public override void Keep()
            {
                foreach (var point in Points) point.Next.CopyTo(point.Plastic, 0);
                done[0] = tried;
            }

            public void StartStep() => done[0] = 0;

            public override double[][] State => Points.Select(p => p.Plastic).Append(done).ToArray();

            public override double Size
            {
                get
                {
                    double sum = 0;
                    foreach (var point in Points)
                        for (int c = 0; c < Forces.Length; c++)
                        {
                            double force = 0;
                            for (int i = 0; i < 4; i++) force += point.B[i * Forces.Length + c] * point.Stress[i];
                            sum += point.Volume * point.Volume * force * force;
                        }
                    return sum;
                }
            }
        }

        private IEnumerable<YieldingPart> YieldingParts(SolverMesh mesh, bool[] yields)
        {
            bool axisymmetric = ProblemType == ProblemTypes.Axisymmetric;
            var laws = Materials.Select((m, i) => yields[i] ? new YieldLaw(m, ProblemType) : default).ToArray();
            foreach (int[] patch in QuadraticElements || ProblemType == ProblemTypes.PlaneStress
                ? Enumerable.Range(0, ElementsNo).Where(i => yields[MaterialOf(i)]).Select(i => new[] { i }) : Patches(mesh, yields))
            {
                var nodes = new List<int>();
                foreach (int i in patch)
                    foreach (int n in mesh.Connectivity.AsSpan(i * mesh.PerElement, mesh.PerElement))
                        if (!nodes.Contains(n)) nodes.Add(n);
                int size = nodes.Count * 2;
                var points = new List<YieldPoint>();
                foreach (int i in patch)
                {
                    var own = mesh.Connectivity.AsSpan(i * mesh.PerElement, mesh.PerElement).ToArray();
                    Node a = mesh.Nodes[own[0]], b = mesh.Nodes[own[1]], c = mesh.Nodes[own[2]];
                    var strains = new double[mesh.PerElement * 8];
                    if (QuadraticElements)
                    {
                        var triangle = new QuadraticTriangle(a, b, c, Thickness, axisymmetric);
                        foreach (var at in QuadraticTriangle.Inner)
                            points.Add(new YieldPoint { Element = i, At = at, Volume = triangle.Strains(at, strains), B = (double[])strains.Clone() });
                        continue;
                    }
                    var flat = new CsTriangle(a, b, c, Thickness, axisymmetric);
                    flat.Strains(strains);
                    var all = new double[4 * size];
                    for (int row = 0; row < 4; row++)
                        for (int k = 0; k < 6; k++) all[row * size + nodes.IndexOf(own[k / 2]) * 2 + k % 2] = strains[row * 6 + k];
                    points.Add(new YieldPoint { Element = i, At = (1 / 3.0, 1 / 3.0, 1 / 3.0), Volume = flat.Volume, B = all });
                }
                if (patch.Length > 1)
                {
                    double volume = points.Sum(p => p.Volume);
                    for (int k = 0; k < size; k++)
                    {
                        double Change(YieldPoint p) => p.B[k] + p.B[size + k] + p.B[3 * size + k];
                        double mean = points.Sum(p => p.Volume * Change(p)) / volume;
                        foreach (var p in points)
                        {
                            double more = (mean - Change(p)) / 3;
                            p.B[k] += more;
                            p.B[size + k] += more;
                            p.B[3 * size + k] += more;
                        }
                    }
                }
                yield return new YieldingPart(nodes.ToArray(), MaterialOf(patch[0]), points.ToArray(), laws[MaterialOf(patch[0])]);
            }
        }

        // Pairs of elements of one material with a common side, as many as possible; an element that is left over joins a pair.
        private List<int[]> Patches(SolverMesh mesh, bool[] yields)
        {
            var neighbours = Enumerable.Range(0, ElementsNo).Select(_ => new List<(int Element, double Length)>(3)).ToArray();
            var open = new Dictionary<(int, int), int>();
            for (int i = 0; i < ElementsNo * 3; i++)
            {
                int a = mesh.Connectivity[i], b = mesh.Connectivity[i - i % 3 + (i + 1) % 3], element = i / 3;
                if (!yields[MaterialOf(element)]) continue;
                var key = a < b ? (a, b) : (b, a);
                if (!open.Remove(key, out int other)) { open[key] = element; continue; }
                if (MaterialOf(other) != MaterialOf(element)) continue;
                double length = Math.Pow(mesh.Nodes[a].X - mesh.Nodes[b].X, 2) + Math.Pow(mesh.Nodes[a].Y - mesh.Nodes[b].Y, 2);
                neighbours[element].Add((other, length));
                neighbours[other].Add((element, length));
            }

            var patchOf = new List<int>[ElementsNo];
            var patches = new List<List<int>>();
            var next = new PriorityQueue<int, (int, int)>(); // those with the fewest free neighbours first
            int Free(int i) => neighbours[i].Count(n => patchOf[n.Element] == null);
            for (int i = 0; i < ElementsNo; i++) if (yields[MaterialOf(i)]) next.Enqueue(i, (Free(i), i));
            while (next.TryDequeue(out int i, out var priority))
            {
                if (patchOf[i] != null) continue;
                int free = Free(i);
                if (free != priority.Item1) { next.Enqueue(i, (free, i)); continue; }
                if (free == 0)
                {
                    var smallest = neighbours[i].Select(n => patchOf[n.Element]).MinBy(p => p.Count);
                    if (smallest == null) patches.Add(smallest = new List<int>());
                    smallest.Add(i);
                    patchOf[i] = smallest;
                    continue;
                }
                int j = neighbours[i].Where(n => patchOf[n.Element] == null).MaxBy(n => n.Length).Element;
                patches.Add(patchOf[i] = patchOf[j] = new List<int> { i, j });
                foreach (var (n, _) in neighbours[i].Concat(neighbours[j]))
                    if (patchOf[n] == null) next.Enqueue(n, (Free(n), n));
            }
            return patches.Select(p => p.ToArray()).ToList();
        }

        // Brings the body from the state it is in to the end of a step in which everything changes evenly.
        private sealed class YieldSolver
        {
            private readonly List<Part> parts;
            private readonly List<SteppedPart> yielding;
            private readonly bool[] free;
            private readonly SparseSolver system;
            private readonly double[] none;
            private readonly bool hasContact;

            public double[] Displacements { get; private set; }

            private double[] support; // supports as they are moved now
            private bool jumped; // the last failure was only a jump, so try that first from now on
            private double largest; // forces at work so far; also what is left after unloading is as exact as they were

            public YieldSolver(List<Part> parts, bool[] free, SparseSolver system)
            {
                (this.parts, this.free, this.system) = (parts, free, system);
                yielding = parts.OfType<SteppedPart>().ToList();
                hasContact = parts.Any(p => p is ContactPart);
                none = new double[free.Length];
                Displacements = new double[free.Length];
                support = new double[free.Length];
            }

            /// <returns>The share of the step that the body can bear, 1 = all of it.</returns>
            /// <param name="right">Nodal forces at the end of the step, less those of the elastic parts for their past.</param>
            /// <param name="scale">What the stiffness of each part is multiplied by in this step.</param>
            /// <param name="longest">Largest share of the step to take at once when something yields.</param>
            public double Advance(double[] right, double[] moves, double[] scale, Func<double[], double[], double[]> elastic, double longest)
            {
                const double exactly = 1 / 500.0; // how well the load at failure is found
                foreach (var p in yielding.OfType<YieldingPart>()) p.StartStep();
                Run(p => p.Try(Displacements, 0));
                double[] start = Multiply(Displacements, scale, false), before = (double[])support.Clone();
                foreach (var p in yielding) Add(start, p, p.Forces, -1);
                double done = 0, step = 1, tooMuch = double.PositiveInfinity;
                double[] last = null; // where the body was one step earlier
                double lastStep = 0;
                while (done < 1)
                {
                    double target = 1 - done - step < 1e-9 ? 1 : done + step;
                    double[] now = start.Zip(right, (a, b) => a + target * (b - a)).ToArray(), at = before.Zip(moves, (a, b) => a + target * (b - a)).ToArray();
                    double[] u = Solve(now, at, scale, elastic, target,
                        last == null ? Displacements : Displacements.Zip(last, (a, b) => a + (a - b) * (target - done) / lastStep).ToArray());
                    if (u != null && target - done > longest * (1 + 1e-9) && yielding.Any(p => p.IsOnPath))
                    {
                        step = longest; // the path matters: go slower
                        continue;
                    }
                    if (u == null && (target - done <= exactly || ((jumped || HasOpenGap) && target - done <= longest * (1 + 1e-9))))
                    {
                        u = Jump(now, at, scale, elastic, target);
                        jumped = u != null;
                        if (jumped && HasOpenGap) tooMuch = double.PositiveInfinity; // it was only not in touch yet
                    }
                    if (u == null)
                    {
                        if (target - done <= exactly) break;
                        tooMuch = target;
                        step = Math.Min(step / 2, longest);
                        continue;
                    }
                    // the next step probably goes on in the same direction
                    (last, lastStep) = yielding.Any(p => p.Yields) ? (Displacements, target - done) : (null, 0);
                    Displacements = u;
                    foreach (var p in yielding) p.Keep();
                    done = target;
                    if (done >= tooMuch) tooMuch = double.PositiveInfinity;
                    step = Math.Min(step * 1.5, 1 - done);
                    if (yielding.Any(p => p.IsOnPath)) step = Math.Min(step, longest);
                    // what was too much from further away may work from here
                    if (done + step >= tooMuch) step = tooMuch - done <= 2 * exactly ? tooMuch - done : (tooMuch - done) / 2;
                }
                Run(p => p.Try(Displacements, done)); // the stresses of the state that was reached
                support = before.Zip(moves, (a, b) => a + done * (b - a)).ToArray();
                foreach (var point in yielding.OfType<YieldingPart>().SelectMany(p => p.Points)) point.FreeBefore += done * (point.Free - point.FreeBefore);
                return done;
            }

            // A part with play may hang on nothing until it has moved through its gap.
            private bool HasOpenGap => hasContact && yielding.Any(p => p is ContactPart { HasOpenGap: true });

            private bool HasTurned => hasContact && yielding.Any(p => p is ContactPart { HasTurned: true });

            // Soil that dilates less than its friction angle can slip into another state all at once. A drag lets it go there
            // in small moves, and is gone when it has come to rest. A body that cannot carry its load never does: null.
            private double[] Jump(double[] right, double[] moves, double[] scale, Func<double[], double[], double[]> elastic, double share)
            {
                var states = yielding.SelectMany(p => p.State).ToList();
                var kept = states.Select(s => (double[])s.Clone()).ToList();
                double[] from = Displacements, rest = null;
                double drag = HasOpenGap ? 1e-5 : 0.1, tried = 1; // what was open when the drag was last left out
                var open = new List<double>();
                for (int i = 0; i < 40 && drag < 100 && rest == null; i++)
                {
                    foreach (var p in yielding) (p.Drag, p.From) = (drag, from);
                    double[] u = Solve(right, moves, scale, elastic, share, from);
                    foreach (var p in yielding) p.Drag = 0;
                    if (u == null) { drag *= 5; continue; }
                    from = u;
                    if (Norm(Displacements) is > 0 and var way && Norm(from.Zip(Displacements, (a, b) => a - b).ToArray()) > way) break; // it flows away
                    foreach (var p in yielding) p.Keep();
                    Run(p => p.Try(from, share));
                    var (left, size) = Unbalance(from, right, scale);
                    open.Add(Norm(left) / size);
                    if (open.Count > 5 && open[^1] > open[^6] / 2 && !HasOpenGap) break;
                    if (open[^1] < Math.Min(1e-3, tried / 3))
                    {
                        tried = open[^1];
                        rest = Solve(right, moves, scale, elastic, share, from);
                    }
                    drag /= 2;
                }
                if (rest == null)
                    for (int i = 0; i < states.Count; i++) kept[i].CopyTo(states[i], 0);
                return rest;
            }

            private void Run(Action<SteppedPart> action) => System.Threading.Tasks.Parallel.ForEach(yielding, action);

            // Null if no balance is found. While borders open and close the open forces may grow for a while, so full steps come first there.
            private double[] Solve(double[] right, double[] moves, double[] scale, Func<double[], double[], double[]> elastic, double share, double[] guess)
                => (hasContact ? Solve(right, moves, scale, elastic, share, guess, true) : null) ?? Solve(right, moves, scale, elastic, share, guess, false);

            private double[] Solve(double[] right, double[] moves, double[] scale, Func<double[], double[], double[]> elastic, double share, double[] guess, bool full)
            {
                var u = (double[])guess.Clone();
                var jump = new double[u.Length];
                bool moved = false;
                for (int i = 0; i < u.Length; i++)
                    if (!free[i]) moved |= (jump[i] = moves[i] - u[i]) != 0;
                foreach (var c in yielding.OfType<ContactPart>()) c.MayTurn = false;
                Run(p => p.Try(u, share));
                foreach (var c in yielding.OfType<ContactPart>()) c.MayTurn = full;
                var (rest, size) = Unbalance(u, right, scale);
                double last = double.PositiveInfinity, least = last, earlier = last;
                bool between = false;
                double pushed = 0; // where a moved support takes everything apart, no force is left to compare with
                for (int i = 0; i < 25; i++)
                {
                    if (!moved && last <= 1e-8 * Math.Max(size, pushed) && !HasTurned) break;
                    if (moved)
                    {
                        var push = Multiply(jump, scale, true);
                        for (int k = 0; k < rest.Length; k++) rest[k] = free[k] ? rest[k] - push[k] : 0;
                        pushed = 0.01 * Norm(rest);
                    }
                    double[] change = Correction(rest, scale, elastic);
                    if (change == null) return null;
                    if (moved)
                        for (int k = 0; k < jump.Length; k++) change[k] += jump[k];

                    // a full step, or less if that leads away from the balance
                    double[] best = null, bestRest = null, tried = null;
                    double bestNorm = double.PositiveInfinity, bestSize = 0, part = between ? 0.5 : 1;
                    for (int cut = 0; cut < (full || moved || i == 0 ? 1 : 4); cut++, part /= 2)
                    {
                        double p = part;
                        var next = tried = u.Zip(change, (a, b) => a + p * b).ToArray();
                        Run(y => y.Try(next, share));
                        var (r, s) = Unbalance(next, right, scale);
                        double norm = Norm(r);
                        if (norm < bestNorm) (best, bestRest, bestNorm, bestSize) = (next, r, norm, s);
                        if (norm < last) break;
                    }
                    if (best == null || bestNorm > (!full ? 1.5 : HasOpenGap ? 1e9 : 1e3) * least) return null;
                    between = full && !between && Math.Abs(bestNorm - earlier) < 0.1 * bestNorm && bestNorm > 1e-6 * bestSize; // to and fro: meet halfway
                    earlier = last;
                    least = Math.Min(least, bestNorm);
                    moved = false;
                    (u, rest, size, last) = (best, bestRest, bestSize, bestNorm);
                    if (u != tried) Run(p => p.Try(u, share)); // the parts hold what was tried last
                }
                if (!(last <= 1e-8 * Math.Max(size, pushed)) || HasTurned) return null;
                largest = Math.Max(largest, Math.Sqrt(yielding.Sum(p => p.Size)));
                return u;
            }

            // Forces that are not balanced yet, and the size of those at work in the elements to compare with.
            private (double[] Open, double Size) Unbalance(double[] u, double[] right, double[] scale)
            {
                var rest = Multiply(u, scale, false);
                double size = Norm(right);
                for (int i = 0; i < rest.Length; i++) rest[i] = free[i] ? right[i] - rest[i] : 0;
                double inside = 0, rounded = 0;
                foreach (var p in yielding)
                {
                    Add(rest, p, p.Forces, 1);
                    inside += p.Size;
                    rounded += p.Rounded;
                }
                for (int i = 0; i < rest.Length; i++) if (!free[i]) rest[i] = 0;
                size = Math.Max(Math.Max(size, Math.Sqrt(inside)), largest);
                // rounding sets a limit to the balance, but one that is off by more than a millionth of the forces is none
                return (rest, Math.Max(size, Math.Min(1e-7 * Math.Sqrt(rounded), 100 * size)));
            }

            private static void Add(double[] all, Part p, double[] own, double sign)
            {
                for (int c = 0; c < own.Length; c++) all[p.Nodes[c / 2] * 2 + c % 2] += sign * own[c];
            }

            // Stiffness, as it is now or elastic, times displacements.
            private double[] Multiply(double[] x, double[] scale, bool now)
            {
                var y = new double[x.Length];
                Span<double> own = stackalloc double[32];
                for (int k = 0; k < parts.Count; k++)
                {
                    var p = parts[k];
                    var matrix = now && p is SteppedPart { Yields: true } yields ? yields.Tangent : p.Stiffness;
                    int[] nodes = p.Nodes;
                    int n = nodes.Length * 2;
                    for (int c = 0; c < nodes.Length; c++) (own[2 * c], own[2 * c + 1]) = (x[nodes[c] * 2], x[nodes[c] * 2 + 1]);
                    for (int r = 0; r < n; r++)
                    {
                        double sum = 0;
                        for (int c = 0; c < n; c++) sum += matrix[r * n + c] * own[c];
                        y[nodes[r / 2] * 2 + r % 2] += scale[k] * sum;
                    }
                }
                return y;
            }

            // Solves the system of the present stiffness. Its rows are not exchanged, so the solution is refined if it needs to be.
            private double[] Correction(double[] rest, double[] scale, Func<double[], double[], double[]> elastic)
            {
                if (!yielding.Any(p => p.Yields)) return Gmres(rest, scale, r => elastic(r, none), 15);
                var lead = system.Factor(parts.Select(p => p is SteppedPart { Yields: true } own ? own.Tangent : p.Stiffness).ToList(), scale, false);
                var x = lead == null ? null : Gmres(rest, scale, lead, 10);
                if (x != null) return x;
                // close to failure a symmetric matrix, which is never singular, leads better than the true one
                lead = system.Factor(parts.Select(p => p is SteppedPart { Yields: true } own ? own.Symmetric : p.Stiffness).ToList(), scale, true);
                return lead == null ? null : Gmres(rest, scale, lead, 80);
            }

            private double[] Gmres(double[] rest, double[] scale, Func<double[], double[]> lead, int most)
            {
                double size = Norm(rest);
                if (size == 0) return new double[rest.Length];
                var basis = new List<double[]> { rest.Select(r => r / size).ToArray() };
                var led = new List<double[]>();
                var h = new double[most + 1, most];
                double[] cos = new double[most], sin = new double[most], g = new double[most + 1];
                g[0] = size;
                for (int k = 0; k < most; k++)
                {
                    var z = lead(basis[k]);
                    led.Add(z);
                    var w = Multiply(z, scale, true);
                    for (int i = 0; i < w.Length; i++) if (!free[i]) w[i] = 0;
                    for (int j = 0; j <= k; j++)
                    {
                        double[] b = basis[j];
                        double dot = 0;
                        for (int i = 0; i < w.Length; i++) dot += w[i] * b[i];
                        h[j, k] = dot;
                        for (int i = 0; i < w.Length; i++) w[i] -= dot * b[i];
                    }
                    double length = Norm(w);
                    if (!double.IsFinite(length)) return null;
                    for (int j = 0; j < k; j++) (h[j, k], h[j + 1, k]) = (cos[j] * h[j, k] + sin[j] * h[j + 1, k], cos[j] * h[j + 1, k] - sin[j] * h[j, k]);
                    double r = Math.Sqrt(h[k, k] * h[k, k] + length * length);
                    if (r == 0) return null;
                    (cos[k], sin[k]) = (h[k, k] / r, length / r);
                    h[k, k] = r;
                    (g[k], g[k + 1]) = (cos[k] * g[k], -sin[k] * g[k]);
                    if (Math.Abs(g[k + 1]) <= 1e-4 * size || length == 0)
                    {
                        var x = new double[rest.Length];
                        for (int j = k; j >= 0; j--)
                        {
                            for (int i = j + 1; i <= k; i++) g[j] -= h[j, i] * g[i];
                            g[j] /= h[j, j];
                            for (int i = 0; i < x.Length; i++) x[i] += g[j] * led[j][i];
                        }
                        return x;
                    }
                    basis.Add(w.Select(v => v / length).ToArray());
                }
                return null;
            }

            private static double Norm(double[] v)
            {
                double sum = 0;
                foreach (double x in v) sum += x * x;
                return Math.Sqrt(sum);
            }
        }
    }
}
