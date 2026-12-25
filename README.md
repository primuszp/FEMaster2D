# FEMaster 2D

[![Tests](https://github.com/primuszp/FEMaster2D/actions/workflows/tests.yml/badge.svg)](https://github.com/primuszp/FEMaster2D/actions/workflows/tests.yml)
[![License: MIT](https://img.shields.io/badge/License-MIT-yellow.svg)](LICENSE)

A finite element program for two-dimensional problems: draw a body, load it, mesh it, solve it and look at the results in one window.
It solves plane stress, plane strain and axisymmetric models, with materials that are elastic, creep or yield, with heat and with contact.
Road pavements are a special case with tools of their own. Written in C# with .NET 8 and WinForms, for Windows.

![A steel bracket under pressure, von Mises stress](assets/model-result.png)

**[Download](#download)** · **[Quick start](#quick-start)** · **[User guide](docs/guide.md)** · **[Examples](#examples)** · **[Build](#build)**

## What it can do

| | |
|---|---|
| ![Thick tube under internal pressure](assets/axisymmetric-tube.png)<br>**[Solids of revolution](docs/guide.md#axisymmetric-problems)**: a thick tube under internal pressure | ![Glued plate with a bushing](assets/materials.png)<br>**[Several materials](docs/guide.md#several-materials)**: a glued plate with a steel bushing |
| ![Footing that lifts off on one side](assets/contact.png)<br>**[Contact with friction](docs/guide.md#contact-with-friction)**: a footing that lifts off on one side | ![Wall under its weight and a side pressure](assets/weight-settlement.png)<br>**[Weight and moved supports](docs/guide.md#weight-and-rotation)**: a wall with a settled footing |
| ![Plastic strain in a CBR test](assets/cbr.png)<br>**[Materials that yield](docs/guide.md#materials-that-yield)**: a steel piston pushed into soil | ![Stress over time under a repeated load](assets/time-history.png)<br>**[Time curves](docs/guide.md#time-curves)**: stress under a load that comes again and again |
| ![A sunny day in the depth of a pavement](assets/sunny-day.png)<br>**[Heat and weather](docs/guide.md#air-and-weather)**: a sunny day in the depth of a road | ![The rut that vehicles make in each hour](assets/vehicles.png)<br>**[Traffic on a pavement](docs/guide.md#vehicles)**: which vehicles do the damage, and when |

**Model**
- Polygons, rectangles and circles on a snap grid; a shape inside another one is a hole, or a part with its own material
- Supports, forces, pressure, temperatures and air on edges and corners with one click; they stay there when the mesh changes
- Weight, rotation, supports that move, and [ground that goes on to infinity](docs/guide.md#infinite-ground)
- Full bond, weak bond, or contact with friction, play and overlap [between bodies and layers](docs/guide.md#borders-between-bodies)
- Automatic mesh of three-node or six-node triangles, finer at the loads if wanted; undo and redo for everything

**Analysis**
- Elastic, [viscoelastic](docs/guide.md#viscoelastic-materials) and [yielding](docs/guide.md#materials-that-yield) materials, and [both together](docs/guide.md#creep-and-yielding-together), in every problem type
- [Material values from laboratory tables](docs/guide.md#material-values-from-tests)
- Steady or changing [temperature](docs/guide.md#temperature), thermal expansion, and materials that soften with heat
- Loads and temperatures that follow [time curves](docs/guide.md#time-curves) or [pulses](docs/guide.md#pulses)
- [Pavements](docs/guide.md#pavements) of any number of layers from a table, with fatigue and ruts over a day or a [year of climate and traffic](docs/guide.md#climate-and-traffic-of-a-year)
- A parallel direct solver (multifrontal, with nested dissection)

**Results**
- Stress, strain, displacement, temperature and plastic strain on the deformed body, at every moment
- Any result [along a line](docs/guide.md#results-along-a-line) or over time at a node, as a chart
- [CSV tables](docs/guide.md#tables) for a spreadsheet, a report with the support reactions, and pictures

The program does not cover vibrations and impacts, large displacements, or cracks. The guide tells the limits of each model.

## Download

Take the newest `FEMaster2D-...-win-x64.zip` from the [releases](https://github.com/primuszp/FEMaster2D/releases), unpack it and start `FEMaster.Form.exe`.
It needs 64-bit Windows 10 or 11 and nothing else. The program is not signed, so Windows may ask before the first start.
If there is no release yet, [build it](#build) from the source.

## Quick start

1. **New** (Ctrl+N): choose the problem type and the material.
2. **Polygon**, **Rectangle** or **Circle**: draw the shape, then its holes.
3. **Fixed**, **Fix x**, **Fix y**, **Force** or **Pressure**: point at an edge or corner and click. A second click with the same support tool removes it.
   The list on the right shows all of them; double-click edits one, Del removes it.
4. **Mesh** (Ctrl+G): generate the triangles. The element size is in the panel on the right.
5. **Run** (F5), then pick a result in the toolbar.

For single nodes: select them first (click, drag a box, or double-click an edge), then press the support or force button.
The program has no fixed units: use any set that fits together, such as mm, N and MPa. Everything else is in the **[user guide](docs/guide.md)**.

## Examples

Open them with *File > Examples*, or from [`FEMaster/FEMaster.Core/Samples`](FEMaster/FEMaster.Core/Samples).

| Example | What it shows |
|---|---|
| `pavement` | [three elastic layers](docs/guide.md#layers-and-wheels) under a wheel |
| `pavement-viscoelastic` | [asphalt that creeps](docs/guide.md#viscoelastic-materials) and recovers after the load |
| `pavement-year` | [a year of climate and traffic](docs/guide.md#climate-and-traffic-of-a-year) |
| `sunny-day` | [a hot day](docs/guide.md#air-and-weather) in the depth of a pavement |
| `traffic-day` | [trucks and buses](docs/guide.md#vehicles) over the hours of a day |
| `pulse-truck`, `pulse-flow-number`, `pulse-press` | [pulses](docs/guide.md#pulses) of a truck, a laboratory test and a press |
| `cbr` | [CBR test](docs/guide.md#example-cbr-test) with a steel piston in five layers of soil |
| `btfemexample`, `coarse`, `notchedspecimen`, `plhole`, `rect`, `smallrect` | small elastic models of the original btFEM program |

## Build

Needs the .NET SDK 8.0 or newer on Windows; Visual Studio 2022 works too.

```bash
git clone https://github.com/primuszp/FEMaster2D.git
cd FEMaster2D
dotnet run --project FEMaster/FEMaster.Form -c Release
```

`dotnet test FEMaster/FEMaster.sln -c Release` runs all tests; this takes some minutes.

**Making a release:** push a tag with the version, such as `v1.0.0`. GitHub then runs the tests, builds the package and publishes it as a release. The same package on this computer:

```bash
dotnet publish FEMaster/FEMaster.Form -p:PublishProfile=release -p:Version=1.0.0 -o FEMaster2D
```

## Project structure

```
FEMaster2D/
├── FEMaster/
│   ├── FEMaster.Core/     solver, elements, materials, mesher, file format, examples
│   ├── FEMaster.Form/     window, dialogs and drawing (WinForms)
│   └── FEMaster.Tests/    tests of all three
├── assets/                pictures of this page and the guide
└── docs/
    ├── guide.md           user guide and file format
    ├── design/            why the larger parts are built as they are
    └── ...                the original btFEM article and source
```

## Origin

FEMaster 2D grew out of **btFEM**, a Visual Basic program described in the article
[Finite Element Analysis in VB.NET](https://www.codeproject.com/Articles/1207954/Finite-Element-Analysis-in-VB-Net) on CodeProject.
The article and its source code are kept in [`docs`](docs/ORIGINAL_SOURCE.md).

## License

[MIT](LICENSE). What comes from btFEM stays under the Code Project Open License, see [NOTICE.md](NOTICE.md).

## Contributing

Issues and pull requests are welcome. The project is meant for education and research.
