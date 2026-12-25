using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.ExceptionServices;
using System.Threading;

namespace FEMaster.Core
{
    // The solver.
    public partial class Model
    {
        /// <summary>
        /// Results from the first instant on; more than one only if something changes with time.
        /// Two steps have the same time where a load jumps: just before and just after.
        /// </summary>
        public TimeStep[] TimeSteps { get; private set; } = Array.Empty<TimeStep>();

        /// <summary>The step that the other results belong to.</summary>
        public int CurrentStep { get; private set; }

        // An element, or the ground beyond one side, with what it remembers of its past.
        private class Part
        {
            public readonly int[] Nodes;
            public readonly int Material;
            public readonly double[] Stiffness;
            public readonly double[] Expansion; // forces for free strains at the corners; null if it has none

            // Displacements of the nodes, then the free strains at the corners. The stress is the elastic one for Effective.
            public double[] Present, Effective;
            public bool IsSide; // of infinite ground
            public int Element = -1; // its index, if it is an elastic one
            public double[][] Memory; // one for each relaxation term

            public Part(int[] nodes, int material, double[] stiffness, double[] expansion)
                => (Nodes, Material, Stiffness, Expansion) = (nodes, material, stiffness, expansion);
        }

        // Nodal forces, and displacements of supports, that change together.
        private sealed record Acting(double[] Loads, double[] Moves);

        // By the number of the curve they follow.
        private static Acting ActingOn(SortedDictionary<int, Acting> acting, int curve, int nDof)
            => acting.TryGetValue(curve, out var known) ? known : acting[curve] = new Acting(new double[nDof], new double[nDof]);

        /// <summary>True if there is a time to follow and something that changes in it: loads, relaxation, heat, or a body that yields.</summary>
        public bool IsTimeDependent => AnalysisTime > 0 && (IsHeatingUp || Conditions.Any(c => c.Curve > 0) || Materials.Any(m => m.Relaxation.Length > 0 || m.Plasticity.IsSet || m.Friction > 0));

        /// <summary>Takes the results of another time step as those of the model.</summary>
        public void ShowTimeStep(int index)
        {
            var step = TimeSteps[index];
            CurrentStep = index;
            CornerStrains = step.CornerStrains;
            CornerStresses = step.CornerStresses;
            CornerPlastic = step.CornerPlastic;
            Reactions = step.Reactions;
            Temperatures = step.Temperatures;
            Split = step.Split;
            Deformations = step.Deformations; // last: HasResults depends on it
        }

        public void Analyse()
        {
            if (ElementsNo == 0) throw new InvalidOperationException("The model has no elements.");
            ValidateMaterial();
            Failure = null;
            if (AnalysisTime == 0 && Conditions.Any(c => c.Curve > 0))
                throw new InvalidOperationException("A load or temperature follows a time curve, so the analysis needs an analysis time.");
            if (AnalysisTime == 0 && Materials.Any(m => m.Plasticity.Viscosity > 0))
                throw new InvalidOperationException("A material with a viscosity needs time to yield: set an analysis time, or set the viscosity to 0.");

            var sliding = SlidingSides();
            var mesh = new SolverMesh(this, sliding.Select(s => (s.A, s.B)).ToList());
            int nDof = mesh.Nodes.Length * 2;
            var materials = Materials.Select(m => new Elasticity(m.YoungModulus, m.PoissonRatio, ProblemType)).ToArray();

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

            var acting = new SortedDictionary<int, Acting>();
            var loads = ActingOn(acting, 0, nDof).Loads;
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
                foreach (int n in mesh.AllOf(support.NodeNo - 1))
                {
                    if (support.RestraintX == 1) isFixed[n * 2] = true;
                    if (support.RestraintY == 1) isFixed[n * 2 + 1] = true;
                }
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
            var isOnAxis = Enumerable.Range(0, nDof).Select(i => axisymmetric && i % 2 == 0 && mesh.Nodes[i / 2].X <= axis).ToArray();
            ApplyConditions(mesh, isFixed, isOnAxis, acting);
            for (int i = 0; i < nDof; i++)
                if (isFixed[i] || isOnAxis[i]) free[i] = false; // no radial motion on the axis
            bool hasBodyForces = Materials.Any(HasBodyForce);
            if (hasBodyForces) ApplyBodyForces(mesh, ActingOn(acting, Lasting, nDof).Loads);
            if (HasTwoWheels && (hasBodyForces || acting.Values.Any(a => a.Moves.Any(m => m != 0))))
                throw new InvalidOperationException("Weight, rotation and moved supports would count twice with a second wheel: take them out, or use one wheel.");

            var yields = Materials.Select(m => m.Plasticity.IsSet).ToArray();
            if (HasTwoWheels && Enumerable.Range(0, ElementsNo).Any(i => yields[MaterialOf(i)]))
                throw new InvalidOperationException("The second wheel is added to the first one, which is only right for elastic materials: take out the yielding, or use one wheel.");

            if (HasTwoWheels && Materials.Any(m => m.Friction != null))
                throw new InvalidOperationException("The second wheel is added to the first one, which is not right where materials can open or slip with friction: use bonds, or one wheel.");

            var expansion = Materials.Select(m => m.Thermal.Expansion).ToArray();
            if (HasTwoWheels && Regions.Length > 0)
                throw new InvalidOperationException("A second wheel needs level layers; outlines with their own material are rings around the first wheel only.");
            if (HasTwoWheels && HasHeatEdges)
            {
                // both would break the sum of the two wheels
                if (expansion.Any(e => e != 0))
                    throw new InvalidOperationException("Thermal expansion cannot be combined with a second wheel: set it to 0, or use one wheel.");
                foreach (var c in Conditions.Where(c => c.IsHeat))
                    for (int i = 0; i < c.Count; i++)
                        if (Contours[c.Contour][(c.First + i) % Contours[c.Contour].Length].Y != Contours[c.Contour][(c.First + i + 1) % Contours[c.Contour].Length].Y)
                            throw new InvalidOperationException("With a second wheel, only level edges can have a temperature or exchange heat.");
            }

            // Everything that has stiffness: the elements in their order, then the infinite ones.
            var parts = new List<Part>(ElementsNo);
            for (int i = 0; i < ElementsNo; i++)
            {
                int material = MaterialOf(i);
                if (yields[material]) continue;
                int[] nodes = mesh.Connectivity.AsSpan(i * mesh.PerElement, mesh.PerElement).ToArray();
                var ke = new double[nodes.Length * nodes.Length * 4];
                var forces = expansion[material] != 0 ? new double[nodes.Length * 6] : null;
                Node a = mesh.Nodes[nodes[0]], b = mesh.Nodes[nodes[1]], c = mesh.Nodes[nodes[2]];
                if (QuadraticElements)
                {
                    var triangle = new QuadraticTriangle(a, b, c, Thickness, axisymmetric);
                    triangle.Stiffness(materials[material], ke);
                    if (forces != null) triangle.Expansion(materials[material], forces);
                }
                else
                {
                    var triangle = new CsTriangle(a, b, c, Thickness, axisymmetric);
                    triangle.Stiffness(materials[material], ke);
                    if (forces != null) triangle.Expansion(materials[material], forces);
                }
                parts.Add(new Part(nodes, material, ke, forces) { Element = i });
            }
            parts.AddRange(YieldingParts(mesh, yields));
            parts.AddRange(Bonds(mesh, sliding));
            parts.AddRange(InfiniteElements(mesh, materials, acting));

            var steps = FollowInTime(mesh, materials, parts, free, isFixed, acting);
            if (HasTwoWheels)
            {
                var find = new ElementFinder(this);
                steps = InParallel(steps, s => AddSecondWheel(s, find));
            }
            TimeSteps = steps.ToArray();
            // curves often end at a small load, so the largest displacement says more than the last moment
            ShowTimeStep(Conditions.Any(c => c.Curve > 0) ? steps.IndexOf(steps.MaxBy(s => s.LargestDisplacement)) : Math.Max(steps.FindLastIndex(s => s.IsLoaded), 0));
        }

        // Poisson's ratio is constant, so the stress of a part is its elastic stress for an "effective" displacement:
        // the held share of the present one plus a memory of the past for each relaxation term. The memory follows
        // the exact solution for a displacement that changes evenly during a step, so long steps stay stable.
        // Free (thermal) strains are remembered in the same way. A warm part relaxes faster: its time runs faster.
        private List<TimeStep> FollowInTime(SolverMesh mesh, Elasticity[] materials,
            List<Part> parts, bool[] free, bool[] isFixed, SortedDictionary<int, Acting> actingOn)
        {
            var relaxation = Materials.Select(m => m.Relaxation).Append(Array.Empty<PronyTerm>()).ToArray(); // the last one is for the bonds, which stay as they are
            var held = relaxation.Select(terms => 1 - terms.Sum(t => t.Share)).ToArray();
            var thermal = Materials.Select(m => m.Thermal).Append(default).ToArray();
            var viscosity = Materials.Select(m => m.Plasticity.Viscosity).Append(0).ToArray();
            var materialsNow = Materials;
            // what yields remembers its strains itself, without the plastic ones
            PronyTerm[] TermsOf(Part part) => part is YieldingPart ? Array.Empty<PronyTerm>() : relaxation[part.Material];
            foreach (var part in parts)
            {
                int size = part.Nodes.Length * 2 + (part.Expansion != null ? 3 : 0);
                part.Present = new double[size];
                part.Effective = new double[size];
                part.Memory = TermsOf(part).Select(_ => new double[size]).ToArray();
                if (part is YieldingPart own)
                    foreach (var point in own.Points) point.Memory = relaxation[part.Material].Select(_ => new double[4]).ToArray();
            }

            // a load curve that nothing follows must not make steps
            var acting = actingOn.Where(l => l.Key > 0 || actingOn.Count == 1 || l.Value.Loads.Any(f => f != 0) || l.Value.Moves.Any(m => m != 0))
                .Select(l => (Curve: LoadCurve(l.Key), l.Value, l.Key)).ToList();
            var steps = Moments(relaxation, thermal, acting.Select(l => l.Key));
            var kept = Kept(steps);
            var temperatures = FollowHeat(steps);

            // Share of a change during a step that is still felt at its end.
            static double Felt(PronyTerm t, double step) => step == 0 ? 1 : -double.ExpM1(-step / t.Time) * t.Time / step;

            // Mean temperature of the corners of a part.
            double MeanAt(Part part, double[] at)
            {
                int corners = part.IsSide ? 2 : part is YieldingPart && !QuadraticElements ? part.Nodes.Length : 3;
                double sum = 0;
                for (int i = 0; i < corners; i++) sum += at[mesh.OriginOf(part.Nodes[i])];
                return sum / corners;
            }

            // Length of a step as each part feels it.
            double[] OwnSteps(int s) => parts.Select(part =>
            {
                if ((relaxation[part.Material].Length == 0 && viscosity[part.Material] == 0) || steps[s].Step == 0) return steps[s].Step;
                return steps[s].Step / thermal[part.Material].Shift((MeanAt(part, temperatures[Math.Max(s - 1, 0)]) + MeanAt(part, temperatures[s])) / 2);
            }).ToArray();

            // The system depends on the length of the step only, unless the relaxation changes with the temperature.
            bool changing = (IsHeatingUp || HasMovingTemperature) && relaxation.Zip(thermal).Any(m => m.First.Length > 0 && m.Second.C1 != 0);
            // Equal steps differ by rounding, which float takes away.
            var solvers = new Dictionary<(float, int), Func<double[], double[], double[]>>();
            (float, int) Key(int s) => ((float)steps[s].Step, changing ? s : 0);
            const int most = 64; // systems kept in memory

            double[] Scale(int step)
            {
                double[] own = OwnSteps(step);
                return parts.Select((p, i) => held[p.Material] + relaxation[p.Material].Sum(t => t.Share * Felt(t, own[i]))).ToArray();
            }

            var system = new SparseSolver(mesh.Order().SelectMany(n => new[] { n * 2, n * 2 + 1 }).Where(i => free[i]).ToArray(),
                parts.Select(p => p.Nodes.SelectMany(n => new[] { n * 2, n * 2 + 1 }).ToArray()).ToList());
            var yielding = parts.OfType<YieldingPart>().ToList();
            var contacts = parts.OfType<ContactPart>().ToList();
            var solver = parts.Any(p => p is SteppedPart) ? new YieldSolver(parts, free, system) : null;
            foreach (var point in yielding.SelectMany(p => p.Points)) point.FreeBefore = 0;
            var before = new double[free.Length]; // loads at the end of the last step

            var results = new List<TimeStep>();
            for (int s = 0; s < steps.Count; s++)
            {
                Cancel.ThrowIfCancellationRequested();
                if (!solvers.ContainsKey(Key(s)))
                {
                    // prepares as many as the computer can do at once
                    if (changing || solvers.Count >= most) solvers.Clear();
                    var ahead = Enumerable.Range(s, steps.Count - s).Where(k => !solvers.ContainsKey(Key(k))).DistinctBy(Key)
                        .Take(changing ? Environment.ProcessorCount : most - solvers.Count).ToList();
                    foreach (var (key, ready) in InParallel(ahead, k => (Key(k), Factor(system, parts, Scale(k))))) solvers[key] = ready;
                }

                double[] loads = new double[free.Length], moves = new double[free.Length];
                bool isLoaded = false;
                foreach (var (curve, full, key) in acting)
                {
                    double factor = steps[s].Factor(curve);
                    isLoaded |= factor != 0 && (key != Lasting || acting.Count == 1);
                    for (int i = 0; i < loads.Length; i++)
                    {
                        loads[i] += factor * full.Loads[i];
                        moves[i] += factor * full.Moves[i];
                    }
                }
                double[] ownSteps = OwnSteps(s);

                // what the stresses would be if nothing moved in this step, but the temperature changed
                for (int p = 0; p < parts.Count; p++)
                {
                    var part = parts[p];
                    var terms = TermsOf(part);
                    int dofs = part.Nodes.Length * 2;
                    Array.Clear(part.Effective);
                    for (int k = 0; k < terms.Length; k++)
                    {
                        double fade = Math.Exp(-ownSteps[p] / terms[k].Time), felt = terms[k].Share * Felt(terms[k], ownSteps[p]);
                        var memory = part.Memory[k];
                        for (int i = 0; i < memory.Length; i++)
                            part.Effective[i] += memory[i] = fade * memory[i] - felt * part.Present[i];
                    }
                    if (part.Expansion == null) continue;
                    for (int i = 0; i < 3; i++)
                    {
                        double strain = thermal[part.Material].Expansion * (temperatures[s][mesh.OriginOf(part.Nodes[i])] - InitialTemperature);
                        part.Present[dofs + i] = strain;
                        part.Effective[dofs + i] += held[part.Material] * strain;
                        for (int k = 0; k < terms.Length; k++)
                        {
                            double now = terms[k].Share * Felt(terms[k], ownSteps[p]) * strain;
                            part.Memory[k][dofs + i] += now;
                            part.Effective[dofs + i] += now;
                        }
                    }
                }
                double[] past = Forces(parts, free.Length);
                double[] right = past.Select((f, i) => loads[i] - f).ToArray(), u;
                double borne = 1;
                if (solver == null) u = solvers[Key(s)](right, moves);
                else
                {
                    double[] scale = Scale(s);
                    var felts = parts.Select((part, p) => part is YieldingPart ? relaxation[part.Material].Select(t => t.Share * Felt(t, ownSteps[p])).ToArray() : null).ToArray();
                    for (int p = 0; p < parts.Count; p++)
                    {
                        if (parts[p] is not YieldingPart part) continue;
                        (part.Viscosity, part.Duration) = (viscosity[part.Material], ownSteps[p]);
                        if (materialsNow[part.Material].Plasticity.Softening > 0) part.Weaker = materialsNow[part.Material].StrengthLeft(MeanAt(part, temperatures[s]));
                        if (felts[p].Length == 0) continue;
                        part.Scale = scale[p];
                        var fades = relaxation[part.Material].Select(t => Math.Exp(-ownSteps[p] / t.Time)).ToArray();
                        foreach (var point in part.Points) point.StartStep(held[part.Material], fades, felts[p], scale[p]);
                    }
                    double longest = steps[s].Step == 0 ? 0.1 : 1; // sudden changes are followed in ten steps or more
                    bool isHeavy = actingOn.TryGetValue(Lasting, out var lasting) && acting.Count > 1 && lasting.Loads.Any(f => f != 0);
                    if (s == 0 && (isHeavy || contacts.Any(c => c.HasOverlap)))
                    {
                        // overlaps and the weight are there before the loads
                        if (isHeavy) before = lasting.Loads;
                        if (solver.Advance(before, new double[free.Length], scale, solvers[Key(s)], longest) < 1)
                            throw new InvalidOperationException(contacts.Any(c => c.HasOverlap) ? "The body cannot carry the overlap of its parts" + (isHeavy ? " and its own weight." : ".") : "The body cannot carry its own weight.");
                    }
                    foreach (var contact in contacts) contact.IsFitted = true;
                    foreach (var part in yielding)
                    {
                        double expansion = thermal[part.Material].Expansion;
                        foreach (var point in part.Points)
                        {
                            double At(int corner) => temperatures[s][CornerNode(point.Element * 3 + corner)];
                            point.Free = expansion * (point.At.P * At(0) + point.At.Q * At(1) + point.At.R * At(2) - InitialTemperature);
                        }
                    }
                    borne = solver.Advance(right, moves, scale, solvers[Key(s)], longest);
                    u = solver.Displacements;
                    for (int p = 0; p < parts.Count; p++)
                        if (parts[p] is YieldingPart part)
                            foreach (var point in part.Points) point.EndStep(felts[p]);
                    if (borne < 1)
                    {
                        string what = contacts.Count > 0 ? "The body fails, or a part of it comes loose," : "The body fails";
                        Failure = steps.Count == 1 || steps[s].Time == 0 ? $"{what} at {borne:0.0%} of the load. The results are those at that load."
                            : $"{what} at time {steps[s].Time - (1 - borne) * steps[s].Step:G5}. The results end before that.";
                        if (s > 0) break; // the last moment it could bear is there already
                        loads = before.Zip(loads, (a, b) => a + borne * (b - a)).ToArray();
                    }
                    before = loads;
                }

                for (int p = 0; p < parts.Count; p++)
                {
                    var part = parts[p];
                    var terms = TermsOf(part);
                    for (int i = 0; i < part.Nodes.Length * 2; i++)
                    {
                        double now = part.Present[i] = u[part.Nodes[i / 2] * 2 + i % 2];
                        part.Effective[i] = (part is YieldingPart own ? own.Scale : held[part.Material]) * now;
                    }
                    for (int k = 0; k < terms.Length; k++)
                    {
                        double felt = terms[k].Share * Felt(terms[k], ownSteps[p]);
                        for (int i = 0; i < part.Nodes.Length * 2; i++)
                            part.Effective[i] += part.Memory[k][i] += felt * part.Present[i];
                    }
                }
                if (kept(steps[s])) results.Add(Collect(mesh, materials, parts, isFixed, loads, steps[s].Time, isLoaded, u, temperatures[s]));
                if (borne < 1) break;
            }
            return results;
        }

        // Keeps the order, and the original exception instead of a wrapped one.
        internal static List<TResult> InParallel<T, TResult>(IEnumerable<T> items, Func<T, TResult> run, CancellationToken cancel = default)
        {
            try
            {
                return items.AsParallel().AsOrdered().WithCancellation(cancel).Select(run).ToList();
            }
            catch (AggregateException e)
            {
                ExceptionDispatchInfo.Throw(e.InnerException);
                throw;
            }
        }

        // Nodal forces of the effective displacements.
        private static double[] Forces(List<Part> parts, int size)
        {
            var forces = new double[size];
            foreach (var part in parts)
            {
                int n = part.Nodes.Length * 2;
                for (int r = 0; r < n; r++)
                {
                    double sum = 0;
                    for (int s = 0; s < n; s++) sum += part.Stiffness[r * n + s] * part.Effective[s];
                    if (part.Expansion != null)
                        for (int s = 0; s < 3; s++) sum -= part.Expansion[r * 3 + s] * part.Effective[n + s];
                    forces[part.Nodes[r / 2] * 2 + r % 2] += sum;
                }
            }
            return forces;
        }

        // Prepares the solution of the system in which the stiffness of each part is multiplied by its scale.
        private static Func<double[], double[], double[]> Factor(SparseSolver system, List<Part> parts, double[] scale)
        {
            var solve = system.Factor(parts.Select(p => p.Stiffness).ToList(), scale, true)
                ?? throw new InvalidOperationException(
                    "The structure can move freely: add supports, connect the loose parts of the mesh, or give a bond to a part that slides away.");

            return (loads, moves) =>
            {
                // what the moved supports push on the free nodes around them
                loads = (double[])loads.Clone();
                bool anyMoves = moves.Any(m => m != 0);
                for (int p = 0; anyMoves && p < parts.Count; p++)
                {
                    int[] nodes = parts[p].Nodes;
                    int n = nodes.Length * 2;
                    for (int b = 0; b < n; b++)
                    {
                        double move = moves[nodes[b / 2] * 2 + b % 2];
                        if (move == 0) continue;
                        for (int a = 0; a < n; a++) loads[nodes[a / 2] * 2 + a % 2] -= scale[p] * parts[p].Stiffness[a * n + b] * move;
                    }
                }
                var u = solve(loads);
                for (int i = 0; i < u.Length; i++) u[i] += moves[i];
                return u;
            };
        }

        // Strains follow from the displacements, stresses from the effective displacements of each material.
        private TimeStep Collect(SolverMesh mesh, Elasticity[] materials, List<Part> parts,
            bool[] isFixed, double[] loads, double time, bool isLoaded, double[] u, double[] temperatures)
        {
            var strains = new double[ElementsNo * 12];
            var stresses = new double[ElementsNo * 12];
            Span<double> part = stackalloc double[12], unused = stackalloc double[4];
            foreach (var p in parts.Where(p => p.Element >= 0))
            {
                var material = materials[p.Material];
                Strain(p.Nodes, p.Effective, part);
                AddFree(p, p.Effective, part, -1);
                for (int k = 0; k < 12; k += 4) material.Stress(part.Slice(k, 4), stresses.AsSpan(p.Element * 12 + k, 4));

                var strain = strains.AsSpan(p.Element * 12, 12);
                Strain(p.Nodes, p.Present, strain);
                AddFree(p, p.Present, strain, -1);
                for (int k = 0; k < 12; k += 4) material.Stress(strain.Slice(k, 4), unused); // for the strain out of the plane
                AddFree(p, p.Present, strain, 1);
            }

            double[] forces = Forces(parts, u.Length), plastic = null;
            var ue = new double[mesh.PerElement * 2];
            foreach (var p in parts.OfType<SteppedPart>())
                for (int c = 0; c < p.Forces.Length; c++) forces[p.Nodes[c / 2] * 2 + c % 2] -= p.Forces[c];
            foreach (var p in parts.OfType<YieldingPart>())
            {
                plastic ??= new double[ElementsNo * 3];
                foreach (var points in p.Points.GroupBy(point => point.Element))
                {
                    int i = points.Key;
                    var at = points.ToArray();
                    int[] nodes = mesh.Connectivity.AsSpan(i * mesh.PerElement, mesh.PerElement).ToArray();
                    for (int c = 0; c < ue.Length; c++) ue[c] = u[nodes[c / 2] * 2 + c % 2];
                    var strain = strains.AsSpan(i * 12, 12);
                    Strain(nodes, ue, strain);
                    // extended to the corners as in elastic elements, unless the stress there would pass the limit
                    bool extend = at.Length == 3 && at.All(point => point.Plastic[4] == 0);
                    for (int corner = 0; corner < 3 && extend; corner++)
                    {
                        for (int j = 0; j < 4; j++) unused[j] = 2 * at[corner].Stress[j] - (at[0].Stress[j] + at[1].Stress[j] + at[2].Stress[j]) / 3;
                        extend = !(p.Law with { Weaker = p.Weaker }).IsBeyond(unused, 0);
                    }
                    for (int corner = 0; corner < 3; corner++)
                    {
                        plastic[i * 3 + corner] = at[corner % at.Length].Plastic[4];
                        for (int j = 0; j < 4; j++)
                        {
                            double Extended(Func<YieldPoint, double> value) => extend ? 2 * value(at[corner]) - (value(at[0]) + value(at[1]) + value(at[2])) / 3 : value(at[corner % at.Length]);
                            stresses[i * 12 + corner * 4 + j] = Extended(point => point.Stress[j]);
                            if (j == 3 && ProblemType == ProblemTypes.PlaneStress) strain[corner * 4 + 3] = Extended(point => point.Strain[3]);
                        }
                    }
                }
            }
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
            int entries = NodesNo + (mesh.Split?.Origins.Length ?? 0);
            for (int i = NodesNo * 2; i < entries * 2; i++) reactions[mesh.OriginOf(i / 2) * 2 + i % 2] += reactions[i];
            return new TimeStep(time, isLoaded, u.AsSpan(0, entries * 2).ToArray(), reactions.AsSpan(0, NodesNo * 2).ToArray(), strains, stresses, temperatures) { Split = mesh.Split, CornerPlastic = plastic };

            // The free strain at the corners; a constant strain gets the mean of them.
            void AddFree(Part p, double[] values, Span<double> strain, int sign)
            {
                if (p.Expansion == null) return;
                var at = values.AsSpan(values.Length - 3);
                for (int k = 0; k < 3; k++)
                {
                    double own = sign * (QuadraticElements ? at[k] : (at[0] + at[1] + at[2]) / 3);
                    strain[k * 4] += own;
                    strain[k * 4 + 1] += own;
                    strain[k * 4 + 3] += own;
                }
            }

            void Strain(int[] nodes, double[] ue, Span<double> strain)
            {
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
