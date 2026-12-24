# FEMaster 2D editor: design and plan

**Intent:** turn the viewer into a program in which a 2D problem can be drawn, meshed, solved and inspected,
and remove the slow assembly, solver and drawing code.

**Approaches considered**
1. *Contour + automatic mesh* (chosen by the owner): draw outlines, the program triangulates them.
2. Mesh editor only: place nodes and triangles by hand. Less code, impractical beyond a few dozen elements.
3. Speed-up only, no editor.

**Decisions**
- A shape drawn inside another shape is a hole (even-odd rule), so there is no separate hole type.
- Mesh: Delaunay refinement (Ruppert) in `MeshGenerator`; element size is a model property, 0 = automatic.
- Solver: sparse Cholesky with geometric nested dissection instead of Jacobi-PCG. A mechanism is reported as an error.
- The "Penalty" menu item never had any effect; it is removed with its dead code.
- Undo: every edit works on a shallow `Model.Snapshot()` and replaces arrays, never mutates shared items.
- File format: still `.fem`. Outlines are stored in `%!` comment lines, which older readers skip;
  plane stress/strain is an optional 8th header field.
- Drawing: the mesh is rasterised into one cached bitmap; mouse movement only copies it.
- Contour edits re-mesh a generated mesh and carry supports and loads over. Imported meshes are left alone.

**Second step: axisymmetric problems and edge conditions**
- `ProblemTypes.Axisymmetric`: same triangle with a hoop strain, integrated at the centroid; stress and strain have a 4th component.
- `Condition`: a support, force or pressure on an outline edge or point. It is turned into nodal values when solving,
  so it does not depend on the mesh. Imported meshes have no outline; there the same tools write to the nodes.

**Third step: six-node elements and a second wheel**
- `QuadraticElements`: the nodes in the middle of the sides are made by the solver (`SolverMesh`) and never stored,
  so editing, meshing, drawing and files did not change. Sides stay straight.
- Results are kept at the three corners of every element, taken at inner points and extended to the corners.
- `WheelSpacing`: the axisymmetric solution is added to itself around the second center, in the vertical plane
  through both. It needs level layers without holes; anything else is reported as an error.

**Fourth step: viscoelastic materials**
- `Relaxation` of the project material and of each `Layer`: Prony terms on Young's modulus, constant Poisson's ratio.
- With a constant Poisson's ratio the stress is the elastic one for an "effective" displacement, so the memory is kept
  per node and term, not per element. The recursion is exact for a displacement that changes evenly during a step.
- Steps are short after each change of the load and then double, so few different systems have to be factored.
- `TimeSteps` holds the results of every step, `ShowTimeStep` picks the one all other code sees.
- Checked against closed formulas and layered elastic theory with the correspondence principle.

**Fifth step: temperature, coupled one way**
- `Model.Heat.cs`: conduction on the three-node mesh, lumped capacity, SDIRK2 in time with the steps of the mechanical solver.
- `Thermal` of the project material and of each `Layer`: conductivity, capacity, expansion, WLF constants.
- The relaxation speed now differs from place to place, so the memory is kept per element. Free strains are remembered like displacements.
- Checked against Timoshenko's hot tube, layers in series, the series solution of a slab, and an integral over time for its stress.

**Sixth step: time curves**
- `TimeCurve`: factor over time, piecewise linear, with jumps and a period. `Condition.Curve` picks one; nothing in it is specific to pavements.
- `Model.Time.cs` plans the steps: they end at every corner of the curves, start short after a jump and grow. Equal steps share one factored system.
- Loads with the same curve share one load vector. Edge temperatures are taken at the stages of the heat solver.
- Checked against the exact creep under repeated pulses, the sum of single loads, and the damped daily wave in deep ground.

**Seventh step: outlines with their own material**
- `Material` is the base of `Layer` and of the new `Region`, which names an outline. `Model.Materials` lists project, layers, regions; `MaterialOf(element)` is the index.
- `Shape` answers what is where: outlines are painted from the largest to the smallest, so holes, inserts and shapes side by side need no extra rules.
- Outlines may share edges but not cross. Edges are split where another outline touches them, and shared parts are meshed once.
- Loads, supports and temperatures act only on the parts of an edge with the body on one side.
- Checked against two tubes on each other (Lame) in all three problem types, a strip in series, and an insert of the same material.

**Eighth step: bond between materials**
- `Material.Bond`: shear stress per unit of slip, at the top of a layer or around an outline; null = fully bonded, and then nothing changes in the solver.
- `SolverMesh` splits the nodes along such borders; `Split` tells the results which element corner moves with which copy. The model's mesh stays whole.
- `Model.Bond.cs` joins each pair of nodes with a spring along the border and a stiff one across it. On smooth outlines the direction turns evenly, so a round pin can turn.
- Checked against layered elastic theory with slip (four bonds), the composite beam with an elastic joint, and a pin under a torque.

**Ninth step: weight, rotation and moved supports**
- `Material.Density` with `Model.Gravity` and `Model.Rotation`; `Model.Weight.cs` turns them into nodal forces with an exact integration.
- A moved support is a `Condition` of the kind `Support` with `MoveX`, `MoveY` and an optional curve. The solver takes its known displacements to the side of the loads.
- What has no curve but is no load (weight, rotation, moved supports) lasts, whatever the load duration is.
- Refused: weight at an infinite edge, and any of these with a second wheel.
- Checked against weight of layers, a rotating disc, a shrink fit (Lame), a rigid stamp on a half-space, and relaxation at constant and growing strain.

**Tenth step: results along a line, tables**
- `Model.Section` cuts the line with every element, so its points lie where the results have their bends; nothing is sampled. Two points at the border of materials.
- `Chart` draws time and section alike; a value that is not a number is a gap.
- `CsvExport` writes section, nodes and history with the separators of the user's settings.
- Checked with a uniform strain along 300 lines (also through nodes and along edges), and with two tubes on each other.

**Eleventh step: pavements of any number of layers**
- `Pavement` turns a table of layers and a wheel into an ordinary axisymmetric model, and reads the table back from one. The solver knows nothing about it.
- `Model.MeshGrowth` lets elements grow with the distance from the loads; the thin layers set their own size anyway.
- `NestedDissection` compares an upright and a level cut. With many thin layers the longer side of the body was the wrong guide.
- `Model.AsphaltLayers`: the asphalt strain is the largest at the bottom of any of them.
- Checked against layered elastic theory with 1, 2, 4, 7 (bonds 1, 0.1 and 0) and 21 layers: deflection within 0.5%, strains within 2% of the largest.

**Non-goals:** rotation of a rigid support, friction, opening of a border, curved elements, DXF import, inertia, plastic strain, time curves on single nodes, heat exchange with air, elastic moduli that depend on temperature.

**Order of work:** core + tests, drawing, editor UI, check in the running program.
