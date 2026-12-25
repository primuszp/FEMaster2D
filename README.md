# FEMaster 2D

[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](https://opensource.org/licenses/MIT)

A 2D finite element editor, solver and visualization tool based on constant-strain triangle elements. Built in C# with .NET and WinForms, FEMaster 2D provides an intuitive interface for analyzing structural mechanics problems in 2D space.

## Overview

FEMaster 2D is a modernized implementation of the classical finite element method for 2D static analysis. It features:

- **Drawing and Meshing**: Outlines with holes, automatic Delaunay mesh generation
- **Direct Solver**: Parallel multifrontal factorization with nested dissection ordering
- **Triangle Element Analysis**: Three-node (constant strain) or six-node (linear strain) triangles
- **Interactive Visualization**: Real-time mesh visualization with deformed shape overlays
- **Post-Processing**: Stress and strain contour plotting with customizable legends
- **Model Import/Export**: Support for custom FEM model file formats

## Features

- **Model Definition**
  - Draw polygons, rectangles and circles on a snap grid; a shape inside another one is a hole
  - Put supports, forces and pressure on an edge or corner with one click; they stay on the outline when the mesh changes
  - Weight, centrifugal force, and supports that move the body by a given distance
  - Infinite edges for ground that goes on beyond the model
  - Generate the mesh from the outlines; it follows when an outline point is moved
  - Any outline can have its own material and element size: bushings, glued joints, reinforcement, bodies side by side
  - Bond between layers and around shapes, from full to free sliding, or contact with friction that can open, with play or overlap for loose pins and press fits
  - Pavements of any number of layers from a table of thickness, modulus and bond or friction, with a mesh that suits them
  - Elements that grow away from the loads
  - Horizontal layers with their own material and element size; the mesh follows their borders
  - Move or delete nodes, edit supports, loads and material, with undo and redo
  - Load and save FEM models with node coordinates, triangular elements, boundary conditions, and applied loads
  - Visual inspection of node numbering, element connectivity, supports, and load distribution

- **Numerical Analysis**
  - Direct solver for static linear analysis, plane stress, plane strain or axisymmetric (solids of revolution)
  - Six-node elements at the switch of a property: much more accurate stresses on the same mesh
  - A second equal wheel beside the first one on layered ground, by adding up the axisymmetric solution
  - Viscoelastic materials (generalized Maxwell model, Prony series) for the project and for each layer, in every problem type:
    creep under load and recovery after it, with a slider for the time
  - Material values from laboratory tables: stiffness over frequency and temperature, strength tests and repeated loads
  - Temperature: steady or transient heat conduction, thermal expansion, and faster relaxation of warm viscoelastic material
  - Time curves: every load and edge temperature can follow its own curve, once or repeated, in every problem type
  - Pavement life: allowed load repetitions `N = k1 * strain^-k2` from the strain at the bottom of the asphalt (the project
    material) and at the top of the subgrade (the lowest layer), with constants you enter; no design rule is built in
  - A day of weather: air, sun, sky and wind warm any edge, hour by hour, and the heat is followed into the body
  - A year of climate and traffic on a pavement: temperature by month and hour, wheels by month and time of day, and the fatigue and rut they add up to
  - Vehicles on a pavement: all axles of a truck roll by, one after the other, and the damage and rut of each kind of vehicle are told, also for every hour of a day
  - Automatic handling of boundary conditions and support reactions
  - Efficient memory-optimized solver implementation

- **Visualization & Post-Processing**
  - Undeformed and deformed mesh visualization with scaling control
  - Contour plots for stress, von Mises stress, strain and displacement
  - Element and node selection with interactive highlighting
  - Any result along a line through the body, as a chart and as a CSV table for a spreadsheet
  - High-quality viewport export as image files (PNG, BMP, etc.)

## Example Result

![Model result](assets/model-result.png)

A thick tube under internal pressure, solved as an axisymmetric problem:

![Axisymmetric tube](assets/axisymmetric-tube.png)

A three-layer road pavement under a wheel load (`Samples/pavement.fem`), radial strain:

![Pavement](assets/pavement.png)

Units are mm and MPa. Asphalt 150 mm (E = 5000, ν = 0.35), granular base 300 mm (E = 300, ν = 0.35), subgrade (E = 50, ν = 0.4)
going on to infinity; 0.7 MPa on a circle of 150 mm radius; layers fully bonded.

The same pavement under two wheels, 360 mm apart, horizontal strain across the axle in the plane of the wheels:

![Two wheels](assets/two-wheels.png)

A pavement with viscoelastic asphalt (`Samples/pavement-viscoelastic.fem`), radial stress just after a load of one second was taken off.
The relaxation terms of the sample are made up; use measured ones for real asphalt:

![Viscoelastic pavement](assets/viscoelastic.png)

Temperature in the same pavement six hours after the surface went from 15 to 45 degrees:

![Temperature](assets/temperature.png)

## Architecture

The project is organized into two main components:

| Component | Purpose |
|-----------|---------|
| **FEMaster.Core** | Core FEM solver, element mathematics, model structure, and matrix operations |
| **FEMaster.Form** | WinForms user interface, visualization layer, and graphics rendering |

## Download

Take the newest `FEMaster2D-...-win-x64.zip` from the [releases](https://github.com/primuszp/FEMaster2D/releases), unpack it and start `FEMaster.Form.exe`.
It needs 64-bit Windows 10 or 11 and nothing else; models to try are in the `Samples` folder. The program is not signed, so Windows may ask before
the first start.

## Building & Running

### Prerequisites
- .NET SDK 8.0 or higher
- Visual Studio 2022 (recommended) or any .NET-compatible IDE

### Build Instructions

```bash
# Clone the repository
git clone https://github.com/Primusz/FEMaster2D.git
cd FEMaster2D

# Build with .NET SDK
dotnet build FEMaster/FEMaster.sln

# Or open in Visual Studio 2022
start FEMaster/FEMaster.sln
```

### Tests

```bash
dotnet test FEMaster/FEMaster.sln
```

### Making a release

Push a tag with the version, such as `v1.0.0`. GitHub then runs the tests, builds the package and publishes it as a release.

```bash
# The same package on this computer
dotnet publish FEMaster/FEMaster.Form -p:PublishProfile=release -p:Version=1.0.0 -o FEMaster2D
```

## Quick Start

1. **New** (Ctrl+N): choose the problem type and the material.
2. **Polygon**, **Rectangle** or **Circle**: draw the shape, then its holes.
3. **Fixed**, **Fix x**, **Fix y**, **Force** or **Pressure**: point at an edge or corner and click. A second click with the same support tool removes it. The list on the right shows all of them; double-click edits one, Del removes it.
4. **Mesh** (Ctrl+G): generate the triangles. The element size is in the panel on the right.
5. **Run** (F5), then pick a result in the toolbar.

For single nodes: select them first (click, drag a box, or double-click an edge), then press the support or force button.

**Axisymmetric problems:** x is the radius (r) and y the axis of revolution (z). Draw half of the section at x >= 0.
Forces are totals for the full ring. Points on the axis cannot move radially; this needs no support.

**Weight and rotation:** give the materials a *Density*, and the project a *Gravity* (downwards) or a *Rotation* in rad/s: around the axis in
axisymmetric problems, otherwise around the point (0, 0). In mm, N and MPa the density is in t/mm3 (steel 7.85e-9) and gravity is 9810 mm/s2;
in m, kN and kPa they are in t/m3 (7.85) and 9.81. Both act from the start and stay. They cannot be combined with a second wheel, and the
ground beyond an infinite edge has no weight, so the material at such an edge must have the density 0; use rollers there instead.

**Moved supports:** click an edge or corner with the **Move** tool and enter the displacement; an empty direction stays free, 0 is fixed. This gives settlements,
rigid stamps, or a sleeve on a shaft that is too big. The displacement stays from the start on, or follows a time curve. All points of the edge move
by the same distance. Where two supports meet, the later one in the list counts, and one on a corner before one on an edge.

![Wall under its weight and a side pressure, with a settled footing](assets/weight-settlement.png)

**Infinite ground:** click the outer edges with the **Infinite** tool instead of supporting them. Displacements then fall as 1 / distance from the load
beyond these edges, which suits a load on a half-space. The edges must be opposite the load. What the infinite part carries is not listed among the reactions.
In plane problems a load that is not balanced has no finite displacement in an infinite body, so only stresses and differences of displacement are meaningful there.

**Several materials:** draw a shape in or beside another one, choose the **Material** tool, click inside the shape and set *Own material* to True
in the panel on the right; then give its values. Until then a shape inside another one is a hole. Shapes may share edges, so a strip can run
right across a body, but they must not cross. Where shapes lie on each other, the smaller one counts; a shape inside a filled one is a hole again.
Supports and loads act on the surface only, not on an edge between two materials.

![Glued plate with a bushing](assets/materials.png)

**Layers:** open *Layers* in the panel on the right. Each layer runs from its *Top* (y) down to the next one; the project material fills what is above.

**Bond:** materials are fully bonded until you enter a *Bond*: *Bond at the top* of a layer in *Layers*, or *Bond* of a shape with its own material,
for all of its border. It is the shear stress that makes the two sides slip by one unit of length, in MPa/mm for example; 0 = slides freely,
empty = fully bonded. The two sides never open or overlap. At a selected node the status bar
shows the slip; its displacement is that of the upper layer, or of the material around the shape. The bond itself does not creep or depend on temperature.

**Every combination works:** elastic, viscoelastic and yielding materials, heat, both kinds of element, bonds, contact and infinite edges can be used in plane stress, plane strain and
axisymmetric models, and a material can be given to the project, to a layer or to an outline with the same result. The exceptions: soil without cohesion
has no strength in plane stress, and a second wheel needs an axisymmetric model of elastic, bonded layers.

**Contact with friction:** enter a friction coefficient instead of a bond: *Friction at the edge* of a shape, or *Friction at the top* of a layer. The two sides can then open, and hold each other only
while they are pressed together, up to friction x pressure; 0 = smooth. This suits footings, retaining walls, sleeves on shafts, pins in holes, or soil in a mould.
Where a part slides or lifts off without end, the program tells at which share of the load. What is left after unloading depends on the way there, so use
*Analysis time* with a time curve or *Load duration* to follow it. Slips are taken as small. Contact works beside
everything else except a second wheel.

**Play and press fits:** with friction, *Gap at the edge* of a shape (or *Gap at the top* of a layer) tells how much smaller the part is than drawn, measured on the radius, not on the diameter.
The drawing itself stays without a gap. A negative value is an overlap: the part is pressed in before the loads come, which gives the pressure and the stresses of the fit.
A loose part may hang on nothing until it touches, so give a round pin some friction or a support; without both it could turn freely, and the program tells so.

![Footing of a wall that lifts off on one side](assets/contact.png)

![Asphalt with a weak bond to the base](assets/layer-bond.png)

**Viscoelastic materials:** Young's modulus is the stiffness at the instant of loading. Each *Relaxation* term is a share of it that fades
away as `exp(-t / relaxation time)`: `E(t) = E * (1 - sum of shares + sum of share * exp(-t / time))`. The shares must stay below 1 in total,
so a pure fluid is not possible; Poisson's ratio is constant. Set the *Analysis time*, and the *Load duration* if the load is taken off again.
Loads that need more than on and off follow time curves (below). The slider below the drawing picks the time of every result shown, the report and the pavement life included.

**Materials that yield:** under *Yielding* give the material its strength; it then keeps a permanent strain, shown as *Plastic strain*.
- Metals: *Yield stress* (von Mises), and *Hardening* if the yield stress grows with the plastic strain.
- Soils and concrete: *Cohesion* and *Friction angle*, and *Dilation angle* if the material swells while it is sheared (Drucker-Prager). In plane strain
  the strength is exactly that of Mohr-Coulomb, otherwise it is the same in compression.

This works with both kinds of element in every problem type, also beside layers, outlines, bonds, temperatures, time curves and infinite edges; the infinite
ground itself and the bonds stay elastic. The weight is put on first, then the loads in steps. If the body cannot carry them all, the program tells at which share of the load
it fails and shows the results at that load. To see what is left after unloading, set *Analysis time* and *Load duration*, or use a time curve.
Three-node elements that yield share their change of volume with a neighbour, so that they are not too stiff; for soils with dilation use six-node elements or a fine mesh.
A second wheel needs elastic materials, and displacements are taken as small.

**Creep and yielding together:** give one material both *Relaxation* terms and a strength, for example asphalt, polymers or hot metal. The part that creeps comes back after unloading, the
plastic part stays. *Viscosity* makes the plastic flow take time (Perzyna): the stress above the strength is the viscosity times the rate of the plastic strain, so a slow wheel
leaves more than a fast one; the WLF constants change this speed too. 0 = it flows at once. A viscosity needs an *Analysis time*. With a time curve for the wheel (a short pulse that repeats) this gives a rut that grows with every wheel, while asphalt that only yields
stops after the first one.

*Softening by heat* makes any strength fall by `exp(-softening * (T - reference temperature))`; 0 = heat does not change it. Measured cohesions of three asphalt mixtures at 40, 50 and 60 degrees
([Huang et al. 2019](https://doi.org/10.3390/app9071489), table 8, for example 0.518, 0.389 and 0.273 MPa) and of another one up to 70 degrees ([Lv and Zhang 2021](https://pmc.ncbi.nlm.nih.gov/articles/PMC8348693/), table 1)
fall by 0.025 to 0.032 per degree. Without it, hot asphalt can seem to rut less than warm asphalt, because it also bends less.

For ruts in asphalt give a *Yield stress* at which slow flow starts, far below the strength in a press. A friction angle of 30 to 40 degrees fits strength tests, but it makes the asphalt right below the wheel,
where the pressure is high, so strong that it hardly flows at any temperature; the settlement then comes from the pulled bottom of the asphalt and follows the wrong hours.

What these models leave out, so that results are not trusted too far:
- the strength limit itself does not change with speed, and the friction angle not with temperature; cohesion does not harden, and nothing cracks
- Poisson's ratio stays the same while the material creeps
- in axisymmetric models and in plane stress the Drucker-Prager cone is fitted to compression. It gives too much strength when the body is pulled apart sideways, and from a friction
  angle of about 37 degrees on it has no limit for plane stress with equal pressure from both sides

**Material values from tests:** *Edit > Fit Material to Tests...* computes them from a measured table, pasted from a spreadsheet, read from a file or typed in, and shows
measured and computed values in one chart. OK gives them to the project, a layer or an outline; Undo takes them back.

| Tests | Columns | Gives |
|---|---|---|
| Stiffness over frequency | temperature, frequency, modulus, phase angle (may be empty) | Young's modulus, *Relaxation* terms (about one for each power of ten in time), WLF constants |
| Strength | confinement, largest axial stress, strain rate | cohesion and friction angle, or the yield stress if the material has one; viscosity |
| Repeated load | confinement, peak axial stress, permanent strain per cycle | the same, from pulses of the given shape and duration |

The axial stress contains the confinement. A value that the tests cannot tell stays as it is: the friction angle needs several confinements, the viscosity several strain rates, and
one stress of a repeated load tells only the viscosity. Use the units of the model. The same tests suit polymers, asphalt, soils or metals.
Please keep in mind:
- the fit covers the times and temperatures that were tested, not more. Below the reference temperature minus C2 there is no WLF shift; C2 is kept large enough for 50 degrees below the coldest test
- the stress above the strength grows in proportion to the strain rate, but in most materials it grows more slowly. Fit the rates that matter, not many powers of ten
- a repeated load leaves more strain in the first cycles than later. The model has no such hardening, so use the straight part of the curve and expect too little strain before it
- the dilation angle becomes 0, because these tests do not measure it

Two published tables are behind the button **Example**. An asphalt mixture at 5 temperatures and 6 frequencies (table D.1 of [report 9-558-1](https://static.tti.tamu.edu/tti.tamu.edu/documents/9-558-1.pdf),
Texas Transportation Institute) is met within 9 % on average. The strength of another one under six confinements ([Huang et al. 2019](https://doi.org/10.3390/app9071489), table 3)
is met within 2 %; cohesion 0.48 MPa and friction angle 29.6 degrees compare with 0.475 MPa and 31.0 degrees in the paper.
For repeated loads no complete published table was found, so that part is checked against the solver only.

![Measured and fitted stiffness of asphalt](assets/material-fit.png)

**Example, CBR test:** `Samples/cbr.fem` pushes a steel piston (diameter 50 mm) at 1.27 mm/min into five layers of soil with different friction angles, in a steel
mould (inside 150 x 120 mm), under a surcharge of 4.5 kg; the friction between mould and soil is 0.35. The movement is a moved support that follows a time curve; *Results > Show Report* lists its force over time.
The CBR is that force divided by 13.2 kN at 2.5 mm and by 20 kN at 5 mm. The soil data are assumed, not measured. The run takes about 10 seconds.

![Force on the piston](assets/cbr-curve.svg)

![Plastic strain under the piston](assets/cbr.png)

**Temperature:** set *At the start* for the whole body, and click edges with the **Temp.** tool to give them another temperature; heat does not pass
through the other edges. The temperature is computed first and then acts on the stresses (not the other way round):
- *Expansion* strains the material where it is not at the starting temperature. These strains are part of all results, also of those for the pavement life;
  leave it 0 to see the wheel load alone.
- *WLF C1, C2, Tref* multiply the relaxation times by `10^(-C1 (T - Tref) / (C2 + T - Tref))`. This changes only materials that creep or have a *Viscosity*.

With a *Heat capacity* of 0 the temperature is steady from the start. Otherwise the body warms up during the *Analysis time*, while loads
without a time curve act from the start as well. Only the ratio of conductivity to heat capacity per volume counts for the speed, for example in mm2/s.
A second wheel allows temperatures on level edges only, and no expansion.

**Air and weather:** the **Air** tool puts air or a liquid beside an edge instead of a fixed temperature. The edge then takes up `h * (air - surface)` per area and time, so the surface finds its own
temperature. This works for any body in every problem type: a cooling fin, a pipe wall, a pavement. A time curve adds its degrees to the temperature of the air.

*Changes with time > Weather of a day...* makes such a curve from the coldest and warmest air, sunrise, sunset, sunshine, wind and the colder sky. Measured weather can be pasted or read as rows of hour, air and
sunshine, also over several days. Sun and sky are put into one temperature: `air + (absorbed * sun - hr * colder sky) / h`, with `h = hc + hr`, `hc = 5.7 + 3.8 * wind` (McAdams, for wind up to 5 m/s) and `hr`
for the radiation around the mean temperature of the surface. A clear sky is about 14 degrees colder than air of 25 degrees, and 24 degrees colder than air of 0 (Swinbank, `0.0552 * T^1.5` in kelvin).

With *Warmed up* in the panel the curves have repeated for a long time before the start, so one day of analysis is enough, and it ends as it began. The clock is shown beside the time.
Draw a line with **Section** from the surface down and tick *Several times* to see a result in the depth at 8 moments of the day.

*File > Examples > sunny-day* is a pavement on a hot day (air 17 to 33 degrees, sunshine up to 900 W/m2) with a wheel every three hours:

| Depth | Warmest | at | Coldest |
|---|---|---|---|
| surface | 56 | 14:20 | 21 |
| 50 mm | 50 | 15:50 | 26 |
| 100 mm | 46 | 17:10 | 29 |
| 200 mm | 42 | 19:40 | 33 |

The same wheel strains the bottom of the asphalt by 131 microstrain at 7 h and by 199 between 16 and 19 h, hours after the warmest air. These temperatures are within 1 degree of a separate calculation
that radiates with the fourth power of the temperature. Rain, evaporation, shade and snow are left out, wind and `h` are the same all day, and the weather of the example is assumed.

![A sunny day in the depth of a pavement](assets/sunny-day.png)

**Time curves:** open **Curves** in the toolbar, or choose *New curve...* under *Changes with time* when you enter a load or temperature.
A curve is a table of times and factors with straight lines between them; two rows with the same time make a jump, and *Repeats after* starts it again.
A load is multiplied by the factor. A temperature is `start + (given - start) * factor`, so a sine curve swings around the temperature at the start.
Set the *Analysis time*, in the same unit as the curves. Examples:
- machine part under an alternating force: a sine curve on the force
- passes of a wheel, a test or a press: **Pulses...** (below); a load that moves: pulses on neighbouring edges, each a little later
- daily temperature: a sine curve that repeats after a day, or measured values pasted from a spreadsheet or read with **From file...**

**Pulses:** the button **Pulses...** in the window of the curves builds the table from a shape (haversine, half sine, triangle, trapezoid or block) and the length of a pulse, given as
- its duration, for example 0.1 s with a repetition after 1 s as in the flow number test AASHTO T 378
- length and speed of a load that passes: 300 mm at 16667 mm/s (60 km/h) is 0.018 s. For a wheel with contact radius `a` the length is `2a` at the surface and about `2(a + z)` at the depth `z`,
  where the stress has spread, so asphalt deep below is loaded for longer
- a frequency: a pulse lasts 1 / frequency

Several pulses are a list of times, or of distances such as the axles of a truck `0; 3600; 4900`, with their sizes `0.6; 1; 1`; pulses that overlap add up. *Start from* fills in ready examples
for a wheel, a truck, laboratory tests, a falling weight and a press. Every value can be changed, afterwards also in the table. Round shapes consist of 12 straight lines.

Three models to try are in *File > Examples*:

| Model | Problem type | What it shows |
|---|---|---|
| `pulse-truck` | axisymmetric | three trucks of three axles at 60 km/h on asphalt that creeps and yields; the rut grows with each |
| `pulse-flow-number` | axisymmetric | 20 cycles of the flow number test on a cylinder of 100 x 150 mm; the shortening grows with every cycle |
| `pulse-press` | plane stress | a steel plate with a hole, pulled twice; it yields in the first pull only |

The asphalt data are assumed, not measured. The pulse stays in one place, so the shear that changes its direction under a rolling wheel is left out.

![Pulses of a truck](assets/pulses.png)

The chart above the slider shows the displayed result at the selected node over time. The body follows without inertia, so vibrations and
impacts are not covered. Viscoelastic strain recovers in the end; only materials that yield keep a permanent strain. Loads on single nodes stay constant.
If the results of all moments take more than about 1 GB, only those at the corners of the curves are kept.

![Time curves](assets/time-curves.png)
![Result over time](assets/time-history.png)

**Pavements:** *File, Pavement...* opens a table of layers: thickness, Young's modulus, Poisson's ratio and the bond to the layer above, or a friction coefficient instead. One layer is a
half-space, and there is no upper limit; 20 thin layers take about two seconds. The lowest layer always goes on to infinity. The size of the model, the infinite
edges, the pressure and the mesh follow from the table, so only **Run** is left. If the model is a pavement already, the same command opens its
layers to change them; curves, temperatures, relaxation and fatigue constants stay. *Problem type* in the table chooses the load: a circle (axisymmetric), a strip without end such as a
track, a wall or an embankment (plane strain), or a plate that is loaded on its edge (plane stress); for the last two the right half of the body is drawn. Under a strip the stresses and
strains are those of theory, but the deflection has no fixed value: it grows with the depth of the model. For the life of the pavement give the number of asphalt layers:
the largest strain at the bottom of any of them counts.

![Pavement of twelve layers](assets/pavement-layers.png)

**Climate and traffic of a year:** *Analyse > Climate and Traffic of a Year...* shows what the seasons, the time of day and the traffic do to a pavement together. *File > Examples > pavement-year* is ready to run.
1. A table gives for each month the temperature of the surface, how far it swings up and down on a day, the wheels per day and the stiffness of the ground (below 1 while it is wet or thaws).
2. The heat is followed down through the layers for every hour of the year.
3. The day is cut into equal parts, each with its share of the traffic, for example six of 4 hours. In each part of each month one wheel passes over the asphalt, which is as warm in every depth
   as it is then on average: 72 wheels in all. How long the wheel acts follows from its speed, its size and half the thickness of the asphalt.
4. Every wheel is multiplied by the traffic, and the damage is added up (Miner). The charts show it by month and by time of day, *Save CSV...* writes all 72 states.

The result also tells what the same traffic would do at a constant temperature, the mean of the year, so the effect of the climate can be read off. In the example June to August make about half of the fatigue, and July and August nearly 90 % of the rut.
- **Fatigue:** `N = k1 * strain^-k2 * (E / Eref)^-k3`, where E is the stiffness of the lowest asphalt layer at the temperature and speed of the wheel, and Eref the one at the temperature at which the law was
  measured. Warm asphalt strains more but also bears more; `k3 = 0` leaves that out. k1 and k2 are those in the panel, under *Pavement life*. The strain is the one without yielding.
- **Rut:** the settlement that a wheel leaves for good, times `wheels^b`. The exponent b is the slope of a repeated load test on logarithmic axes, often 0.4 to 0.5. This needs a layer that yields.
- **Vehicles:** with *The vehicles of Analyse > Vehicles pass* whole trucks take the place of the single wheel. The wheels of the months then only tell how the traffic changes over the year. The result names the vehicles
  that do the most; this takes about four minutes.
- **Weather...** finds the temperature, the swing and the hottest hour of the chosen month from a day of air, sun and wind, as the wave that comes closest to the surface of that day. The hottest hour is the same for all months.
- **Life:** the year is repeated, with traffic that grows by a given share each year, until the damage is 1 or the rut has the given depth.

The model needs the heat conductivity and capacity of every layer, and asphalt with relaxation terms and WLF constants (see *Material values from tests*); without them the temperature changes nothing.
All times are in seconds. Please keep in mind:
- the temperature is that of the surface, not of the air; under the summer sun it is much warmer. Each month has average days, without heat waves or cold spells, which makes the rut too small
- all wheels are in the same track, and like the load of the model unless vehicles pass
- stresses from the temperature itself (cracks in the cold), rain, frost heave and ageing are left out
- the numbers are as good as the fatigue law, the strength and b. The asphalt stiffness of the example is measured; its strength, fatigue, climate and traffic are assumed

![Fatigue of the asphalt over the months](assets/pavement-year.png)

**Vehicles:** *Analyse > Vehicles...* lets whole trucks roll over an axisymmetric pavement (*File > Examples > traffic-day* is a good start). Each vehicle has a number per day, a speed and any number of axles:
the place behind the front, the load on one side, and the distance between twin wheels (0 = one wheel). *Run* shows
- the strain at the bottom of the asphalt, across and along the road, and at the top of the ground, while the chosen vehicle rolls by
- which vehicles do the damage, in % of all, and how many wheels like the load of the model do as much to the asphalt as one pass
- the rut, if a material yields, and how much of it comes from each kind of vehicle
- the life if every day has this temperature and traffic

*Temperatures of the layers* is one temperature, the one that the model shows now, or the **24 hours of its day**: the weather beside the loaded surface (see *Air and weather*), when every day is like the one before.
Each hour then has its own temperature in every depth and its share of the traffic, and the charts show the fatigue and the rut by hour, for all traffic and for one pass of the chosen vehicle. This tells when a restriction for
heavy vehicles helps: in the example 76 % of the rut comes from 15 to 19 h, with 26 % of the vehicles, but only 38 % of the fatigue of the asphalt in its worst four hours, from 12 to 16 h. A day takes two to four minutes if the asphalt can yield, otherwise half a minute.

How it works: for each size of wheel the pavement is computed once under a load that is put on and stays, and a rolling wheel is the sum of such loads along its way. This holds for elastic and viscoelastic layers, so
yielding is left out of the strains, and layers that can open or slip with friction are refused. Axles that are close together are added up before the damage is counted: along the road they ease each other, across it they make it worse.
Each peak counts with the fall before or after it (rainflow), then Miner's sum is taken at the place where all vehicles together do the most: under the middle of the track, or under one wheel of a pair.
The rut comes from separate runs with the yielding layers: the axles press one after the other on the same place, each as long as its wheel is felt in the middle of the asphalt. What the first pass leaves is multiplied by `passes^b`,
as in the year. In a day or a year every vehicle is followed in the states that make up 90 % of the rut; in the others its settlement is estimated from that of the largest wheel. The sum stays within about 1 %, but a light vehicle in a cool hour can be 30 % off.
Please keep in mind:
- every wheel has the pressure of the model, so a heavier one is felt over a larger circle; all vehicles drive in the same track
- the other side of the axle is left out, and so are rolling friction and braking. For the rut also the second wheel of a pair, and the shear that changes its direction under a rolling wheel
- the vehicles that are there at first are assumed, with lengths in mm and forces in N
- the depth of the rut depends very much on the strength: 0.8 instead of the assumed 0.6 MPa makes it about twenty times smaller in the example. Without tests on the asphalt trust the hours and the ranking of the vehicles more than the millimetres
- the strain at the bottom of the asphalt changes by about 2 % with the elements, so the damage changes by about 10 %

![The rut that vehicles make in each hour of a hot day](assets/vehicles.png)

**Fine mesh at the load only:** with *Size growth* in the panel on the right, for example 0.1, the element sizes are those at the loads on the outlines,
and elements further away are larger. This works in every kind of problem.

**Results along a line:** choose the **Section** tool and click two points. The chart below the drawing shows the displayed result from A to B on the
undeformed body; point at the chart to read a value. Between two materials the stress may jump, and then both values are shown; outside the body there is a gap.
The line is not saved with the model.

![Radial stress through the layers of a pavement](assets/section.png)

**Tables:** *Save CSV...* beside the chart, or the **Results** menu: the section, all nodes, or all time steps at the selected node, each with
every kind of result. Except for the last one they hold the time that is displayed. A node or point between two materials has a row for each. The separators
are those of Windows, so Excel on the same computer opens the files directly.

The right mouse button pans, the wheel zooms, Esc returns to selection and Del deletes it.

## File Format

`.fem` files are comma separated text; `%` starts a comment. The optional 8th header value is the problem type: 0 plane stress, 1 plane strain, 2 axisymmetric.
Outlines with their supports and loads are kept in `%!contour`, `%!condition` and `%!mesh` comment lines, layers in `%!layer`,
outlines with their own material in `%!region` (outline number from 0, E, nu, element size),
viscoelastic terms in `%!relaxation` (0 = project material, then the layers from the top down, then the regions) and `%!time`,
thermal data in `%!thermal` (numbered in the same way) and `%!temperature`, `%!warmedup` for a start after many rounds of the curves, bonds in `%!bond` and densities in `%!density` (also),
friction at borders in `%!friction` and gaps in `%!gap` (also),
strengths in `%!yield` (also: yield stress, hardening, cohesion, friction angle, dilation angle, viscosity, softening by heat), gravity and rotation in `%!body`,
climate and traffic in `%!year` (hottest hour, speed, growth, temperature of the fatigue law, k3, b, rut depth, parts of the day, 4 values for each month, shares of the parts),
vehicles in `%!vehicles` (temperature of the fatigue law, k3, b, rut depth, shares of the parts of the day) and then `%!vehicle` for each (number per day, speed, 3 values for each axle, then `name`),
time curves in `%!curve` (period, then time and factor of each point, then `name`). Other readers
of the format skip these, so they do not see supports and loads given on outlines, and use one material everywhere.

## Technical Background

This project is a C# modernization of the original **btFEM** Visual Basic project, based on the finite element theory and algorithms described in the foundational CodeProject article:

> **"Finite Element Analysis in VB.NET"** — Original research and implementation guide  
> [View on CodeProject](https://www.codeproject.com/Articles/1207954/Finite-Element-Analysis-in-VB-Net)

The modernization includes:
- Contemporary .NET architecture and best practices
- Improved computational performance in the solver
- Enhanced WinForms UI with modern styling
- Cleaned codebase with better separation of concerns

## Documentation

Original research and theoretical foundation:
- `docs/Finite Element Analysis in VB.pdf` — Complete FEA theory and implementation guide
- `docs/btFEM-original-VB-source.zip` — Original VB.NET source code (archived from CodeProject)
- `docs/ORIGINAL_SOURCE.md` — Attribution and reference information

## Project Structure

```
FEMaster2D/
├── FEMaster/
│   ├── FEMaster.Core/       # FEM solver and element mathematics
│   ├── FEMaster.Form/       # WinForms UI and graphics layer
│   └── FEMaster.Tests/      # Solver, mesher and editor tests
├── assets/                   # Screenshots and visual assets
└── docs/                     # Original documentation and references
```

## Notes

- The legacy VB source code is archived separately, not included in this repository for clarity and maintainability
- Development and build artifacts are excluded via `.gitignore`

## License

This project is provided as-is for educational and research purposes. Please refer to the LICENSE file for details.

## Contributing

Contributions are welcome! Feel free to submit issues and pull requests to help improve FEMaster 2D.
