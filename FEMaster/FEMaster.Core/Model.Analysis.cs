using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;

namespace FEMaster.Core
{
    // The solver.
    public partial class Model
    {
        /// <summary>
        /// Results from the instant of loading on; more than one only with viscoelastic materials.
        /// Two steps have the same time where the loads are taken off: just before and just after.
        /// </summary>
        public TimeStep[] TimeSteps { get; private set; } = Array.Empty<TimeStep>();

        /// <summary>The step that the other results belong to.</summary>
        public int CurrentStep { get; private set; }

        /// <summary>True if the materials have relaxation terms and a time to follow them.</summary>
        public bool IsTimeDependent => AnalysisTime > 0 && (Relaxation.Length > 0 || Layers.Any(l => l.Relaxation.Length > 0));

        /// <summary>Takes the results of another time step as those of the model.</summary>
        public void ShowTimeStep(int index)
        {
            var step = TimeSteps[index];
            CurrentStep = index;
            CornerStrains = step.CornerStrains;
            CornerStresses = step.CornerStresses;
            Reactions = step.Reactions;
            Deformations = step.Deformations; // last: HasResults depends on it
        }

        public void Analyse()
        {
            if (ElementsNo == 0) throw new InvalidOperationException("The model has no elements.");
            ValidateMaterial();

            var mesh = new SolverMesh(this);
            int nDof = mesh.Nodes.Length * 2;
            var materials = Layers.Select(l => new Elasticity(l.YoungModulus, l.PoissonRatio, ProblemType))
                .Prepend(new Elasticity(YoungModulus, PoissonRatio, ProblemType)).ToArray();

            bool axisymmetric = ProblemType == ProblemTypes.Axisymmetric;
            double axis = 1e-9 * Nodes.Max(n => Math.Abs(n.X)); // anything closer is on the axis
            if (axisymmetric && Nodes.Any(n => n.X < -axis))
                throw new InvalidOperationException("An axisymmetric model must lie on the right of the axis (X >= 0).");
            foreach (var e in Elements)
                if (CsTriangle.SignedDoubleArea(Nodes[e.Node1 - 1], Nodes[e.Node2 - 1], Nodes[e.Node3 - 1]) == 0)
                    throw new InvalidOperationException($"Element {e.ElementNo} has zero area.");

            // Nodes without elements have no stiffness, so they stay out of the system.
            var free = new bool[nDof];
            foreach (int n in mesh.Connectivity) free[n * 2] = free[n * 2 + 1] = true;

            var loads = new double[nDof];
            foreach (var load in PointLoads)
            {
                int dof = (load.NodeNo - 1) * 2;
                if (!free[dof])
                    throw new InvalidOperationException($"Node {load.NodeNo} is loaded but belongs to no element.");
                loads[dof] += load.Fx;
                loads[dof + 1] += load.Fy;
            }

            var isFixed = new bool[nDof];
            foreach (var support in Supports)
            {
                if (support.RestraintX == 1) isFixed[support.NodeNo * 2 - 2] = true;
                if (support.RestraintY == 1) isFixed[support.NodeNo * 2 - 1] = true;
            }
            if (QuadraticElements && SupportsNo > 0)
            {
                // A boundary side with both ends supported is supported all along.
                foreach (var (a, b, _) in BoundaryEdges())
                {
                    int middle = mesh.Side(a, b)[2];
                    for (int d = 0; d < 2; d++) isFixed[middle * 2 + d] = isFixed[a * 2 + d] && isFixed[b * 2 + d];
                }
            }
            ApplyConditions(mesh, isFixed, loads);
            for (int i = 0; i < nDof; i++)
                if (isFixed[i] || (axisymmetric && i % 2 == 0 && mesh.Nodes[i / 2].X <= axis)) free[i] = false; // no radial motion on the axis

            // Everything that has stiffness: the elements in their order, then the infinite ones.
            var parts = new List<(int[] Nodes, int Material, double[] Stiffness)>(ElementsNo);
            for (int i = 0; i < ElementsNo; i++)
            {
                int[] nodes = mesh.Connectivity.AsSpan(i * mesh.PerElement, mesh.PerElement).ToArray();
                int material = LayerOf(Elements[i]);
                var ke = new double[nodes.Length * nodes.Length * 4];
                Node a = mesh.Nodes[nodes[0]], b = mesh.Nodes[nodes[1]], c = mesh.Nodes[nodes[2]];
                if (QuadraticElements) new QuadraticTriangle(a, b, c, Thickness, axisymmetric).Stiffness(materials[material], ke);
                else new CsTriangle(a, b, c, Thickness, axisymmetric).Stiffness(materials[material], ke);
                parts.Add((nodes, material, ke));
            }
            parts.AddRange(InfiniteElements(mesh, materials, loads));

            var steps = FollowInTime(mesh, materials, parts, free, isFixed, loads);
            if (HasTwoWheels)
            {
                var find = new ElementFinder(this);
                steps = InParallel(steps, s => AddSecondWheel(s, find));
            }
            TimeSteps = steps.ToArray();
            ShowTimeStep(steps.FindLastIndex(s => s.IsLoaded));
        }

        // Poisson's ratio is constant, so every stress of a material is its elastic stress for an "effective" displacement:
        // the held share of the present one plus a memory of the past for each relaxation term. The memory follows
        // the exact solution for a displacement that changes evenly during a step, so long steps stay stable.
        private List<TimeStep> FollowInTime(SolverMesh mesh, Elasticity[] materials,
            List<(int[] Nodes, int Material, double[] Stiffness)> parts, bool[] free, bool[] isFixed, double[] loads)
        {
            var order = NestedDissection.Order(mesh.Nodes, mesh.Connectivity, mesh.PerElement);
            var relaxation = Layers.Select(l => l.Relaxation).Prepend(Relaxation).ToArray();
            var held = relaxation.Select(terms => 1 - terms.Sum(t => t.Share)).ToArray();
            var memory = relaxation.Select(terms => terms.Select(_ => new double[free.Length]).ToArray()).ToArray();
            var effective = relaxation.Select(_ => new double[free.Length]).ToArray();

            var results = new List<TimeStep>();
            var u = new double[free.Length];
            var steps = IsTimeDependent ? Steps(relaxation).ToArray() : new[] { (Step: 0.0, IsLoaded: true) };

            // share of a displacement change during a step that is still felt at its end
            static double Felt(PronyTerm t, double step) => step == 0 ? 1 : -double.ExpM1(-step / t.Time) * t.Time / step;

            // The system depends on the length of the step only, and there are few different ones.
            var solvers = InParallel(steps.Select(s => s.Step).Distinct(), step => (Step: step, Solve:
                Factor(order, parts, relaxation.Select((terms, m) => held[m] + terms.Sum(t => t.Share * Felt(t, step))).ToArray(), free)))
                .ToDictionary(s => s.Step, s => s.Solve);

            double time = 0;
            foreach (var (step, isLoaded) in steps)
            {
                time += step;

                // what the stresses would be if nothing moved in this step
                for (int m = 0; m < relaxation.Length; m++)
                {
                    Array.Clear(effective[m]);
                    for (int k = 0; k < relaxation[m].Length; k++)
                    {
                        var term = relaxation[m][k];
                        double fade = Math.Exp(-step / term.Time), felt = term.Share * Felt(term, step);
                        for (int i = 0; i < u.Length; i++)
                        {
                            memory[m][k][i] = fade * memory[m][k][i] - felt * u[i];
                            effective[m][i] += memory[m][k][i];
                        }
                    }
                }
                double[] past = Forces(parts, effective);
                u = solvers[step](past.Select((f, i) => (isLoaded ? loads[i] : 0) - f).ToArray());

                for (int m = 0; m < relaxation.Length; m++)
                {
                    for (int i = 0; i < u.Length; i++) effective[m][i] = held[m] * u[i];
                    for (int k = 0; k < relaxation[m].Length; k++)
                    {
                        double felt = relaxation[m][k].Share * Felt(relaxation[m][k], step);
                        for (int i = 0; i < u.Length; i++) effective[m][i] += memory[m][k][i] += felt * u[i];
                    }
                }
                results.Add(Collect(mesh, materials, parts, isFixed, isLoaded ? loads : new double[loads.Length], time, isLoaded, u, effective));
            }
            return results;
        }

        // Keeps the order, and the original exception instead of a wrapped one.
        private static List<TResult> InParallel<T, TResult>(IEnumerable<T> items, Func<T, TResult> run)
        {
            try
            {
                return items.AsParallel().AsOrdered().Select(run).ToList();
            }
            catch (AggregateException e)
            {
                ExceptionDispatchInfo.Throw(e.InnerException);
                throw;
            }
        }

        // Step lengths, short after each change of the load and then longer and longer. A step of 0 is the change itself.
        private IEnumerable<(double Step, bool IsLoaded)> Steps(PronyTerm[][] relaxation)
        {
            double fastest = relaxation.SelectMany(t => t).Min(t => t.Time);
            double loaded = LoadDuration > 0 ? Math.Min(LoadDuration, AnalysisTime) : AnalysisTime;
            foreach (var (length, isLoaded) in new[] { (loaded, true), (AnalysisTime - loaded, false) })
            {
                if (length <= 0) continue;
                yield return (0, isLoaded);

                const int equal = 5; // steps before the length doubles
                double step = Math.Clamp(fastest / 10, length / 1e4, length / 20), rest = length;
                for (; rest > 2 * equal * step; step *= 2)
                {
                    for (int i = 0; i < equal; i++) yield return (step, isLoaded);
                    rest -= equal * step;
                }
                int count = (int)Math.Ceiling(rest / step - 1e-9);
                for (int i = 0; i < count; i++) yield return (rest / count, isLoaded);
            }
        }

        private static double[] Forces(List<(int[] Nodes, int Material, double[] Stiffness)> parts, double[][] displacement)
        {
            var forces = new double[displacement[0].Length];
            foreach (var (nodes, material, stiffness) in parts)
            {
                double[] u = displacement[material];
                int n = nodes.Length * 2;
                for (int r = 0; r < n; r++)
                {
                    double sum = 0;
                    for (int s = 0; s < n; s++) sum += stiffness[r * n + s] * u[nodes[s / 2] * 2 + s % 2];
                    forces[nodes[r / 2] * 2 + r % 2] += sum;
                }
            }
            return forces;
        }

        // Prepares the solution of the system in which the stiffness of each material is multiplied by its scale.
        private static Func<double[], double[]> Factor(int[] order,
            List<(int[] Nodes, int Material, double[] Stiffness)> parts, double[] scale, bool[] free)
        {
            var map = new int[free.Length];
            Array.Fill(map, -1);
            int nFree = 0;
            foreach (int node in order)
            {
                if (free[node * 2]) map[node * 2] = nFree++;
                if (free[node * 2 + 1]) map[node * 2 + 1] = nFree++;
            }

            // only the upper triangle of each symmetric matrix is stored
            int size = parts.Sum(p => p.Nodes.Length * (p.Nodes.Length * 2 + 1));
            var rows = new int[size];
            var cols = new int[size];
            var values = new double[size];
            int count = 0;
            foreach (var (nodes, material, stiffness) in parts)
            {
                int n = nodes.Length * 2;
                for (int a = 0; a < n; a++)
                {
                    int row = map[nodes[a / 2] * 2 + a % 2];
                    if (row < 0) continue;
                    for (int b = 0; b < n; b++)
                    {
                        int col = map[nodes[b / 2] * 2 + b % 2];
                        if (col < row) continue;
                        rows[count] = row;
                        cols[count] = col;
                        values[count++] = scale[material] * stiffness[a * n + b];
                    }
                }
            }
            var factor = SparseCholesky.Factor(nFree, rows, cols, values, count)
                ?? throw new InvalidOperationException(
                    "The structure can move freely: add supports, or connect the loose parts of the mesh.");

            return loads =>
            {
                var f = new double[nFree];
                for (int i = 0; i < map.Length; i++)
                    if (map[i] >= 0) f[map[i]] = loads[i];
                double[] solution = factor.Solve(f);
                var u = new double[map.Length];
                for (int i = 0; i < map.Length; i++)
                    if (map[i] >= 0) u[i] = solution[map[i]];
                return u;
            };
        }

        // Strains follow from the displacements, stresses from the effective displacements of each material.
        private TimeStep Collect(SolverMesh mesh, Elasticity[] materials, List<(int[] Nodes, int Material, double[] Stiffness)> parts,
            bool[] isFixed, double[] loads, double time, bool isLoaded, double[] u, double[][] effective)
        {
            var strains = new double[ElementsNo * 12];
            var stresses = new double[ElementsNo * 12];
            Span<double> part = stackalloc double[12], unused = stackalloc double[4];
            for (int i = 0; i < ElementsNo; i++)
            {
                var (nodes, material, _) = parts[i];
                Strain(nodes, effective[material], part);
                for (int k = 0; k < 12; k += 4) materials[material].Stress(part.Slice(k, 4), stresses.AsSpan(i * 12 + k, 4));

                var strain = strains.AsSpan(i * 12, 12);
                Strain(nodes, u, strain);
                for (int k = 0; k < 12; k += 4) materials[material].Stress(strain.Slice(k, 4), unused); // for the strain out of the plane
            }

            double[] forces = Forces(parts, effective);
            var reactions = new double[u.Length];
            for (int i = 0; i < u.Length; i++) reactions[i] = isFixed[i] ? forces[i] - loads[i] : 0;
            // The middle of a side is not a node of the model, so its share goes to the ends.
            foreach (var (side, middle) in mesh.Middles)
            {
                for (int d = 0; d < 2; d++)
                {
                    reactions[side.A * 2 + d] += reactions[middle * 2 + d] / 2;
                    reactions[side.B * 2 + d] += reactions[middle * 2 + d] / 2;
                }
            }
            return new TimeStep(time, isLoaded, u.AsSpan(0, NodesNo * 2).ToArray(), reactions.AsSpan(0, NodesNo * 2).ToArray(), strains, stresses);

            void Strain(int[] nodes, double[] displacement, Span<double> strain)
            {
                Span<double> ue = stackalloc double[12];
                for (int j = 0; j < nodes.Length * 2; j++) ue[j] = displacement[nodes[j / 2] * 2 + j % 2];
                Node a = mesh.Nodes[nodes[0]], b = mesh.Nodes[nodes[1]], c = mesh.Nodes[nodes[2]];
                bool axisymmetric = ProblemType == ProblemTypes.Axisymmetric;
                if (QuadraticElements)
                {
                    new QuadraticTriangle(a, b, c, Thickness, axisymmetric).CornerStrains(ue, strain);
                    return;
                }
                new CsTriangle(a, b, c, Thickness, axisymmetric).Strain(ue, strain.Slice(0, 4));
                strain.Slice(0, 4).CopyTo(strain.Slice(4));
                strain.Slice(0, 4).CopyTo(strain.Slice(8));
            }
        }
    }
}
