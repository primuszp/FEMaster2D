using System;
using System.Collections.Generic;
using System.Linq;

namespace FEMaster.Core
{
    /// <summary>
    /// The open document: the current model with undo, redo and change tracking.
    /// </summary>
    public sealed class ModelEditor
    {
        private const int MaxUndo = 100;

        private readonly List<Model> undo = new List<Model>();
        private readonly Stack<Model> redo = new Stack<Model>();
        private Model saved;

        public Model Model { get; private set; } = new Model();

        public bool IsDirty => Model != saved;
        public bool CanUndo => undo.Count > 0;
        public bool CanRedo => redo.Count > 0;

        public event Action Changed;

        public ModelEditor() { saved = Model; }

        /// <summary>Opens another model and forgets the history.</summary>
        public void Open(Model model)
        {
            undo.Clear();
            redo.Clear();
            Model = saved = model;
            Changed?.Invoke();
        }

        public void MarkSaved()
        {
            saved = Model;
            Changed?.Invoke();
        }

        /// <summary>Runs one undoable edit. If it throws, the model stays as it was.</summary>
        /// <param name="keepResults">True if the edit does not change what the solver computes.</param>
        public void Apply(Action<Model> edit, bool keepResults = false)
        {
            var next = Model.Snapshot();
            if (!keepResults) next.ClearResults();
            edit(next);

            undo.Add(Model);
            if (undo.Count > MaxUndo) undo.RemoveAt(0);
            redo.Clear();
            // the results of many time steps take too much memory to keep a hundred of them
            if (!keepResults)
                foreach (var m in undo.Where(m => m.TimeSteps.Length > 1)) m.ClearResults();
            Model = next;
            Changed?.Invoke();
        }

        /// <summary>Changes the outlines and regenerates the mesh if it came from them.</summary>
        public void SetContours(IEnumerable<(double X, double Y)[]> contours)
        {
            Apply(m =>
            {
                var changed = contours.ToArray();
                MeshGenerator.Validate(changed);
                if (m.IsMeshGenerated) MeshGenerator.Generate(m, changed);
                else m.Contours = changed;
            });
        }

        /// <summary>Splits every element into four.</summary>
        public void RefineMesh() => Apply(MeshRefiner.Refine);

        /// <summary>Fills an outline with its own material; null takes it away.</summary>
        public void SetRegion(int contour, Material material)
        {
            Apply(m =>
            {
                var old = m.Regions.FirstOrDefault(r => r.Contour == contour);
                m.Regions = m.Regions.Where(r => r.Contour != contour).Concat(material == null ? Array.Empty<Region>() : new[] { new Region(contour, material) }).ToArray();
                m.ValidateMaterial();
                if (m.IsMeshGenerated && old?.MeshSize != material?.MeshSize) MeshGenerator.Generate(m);
            });
        }

        /// <summary>Deletes an outline with its material, supports and loads.</summary>
        public void RemoveContour(int index)
        {
            Apply(m =>
            {
                m.Conditions = m.Conditions.Where(c => c.Contour != index)
                    .Select(c => c.Contour > index ? c with { Contour = c.Contour - 1 } : c).ToArray();
                m.Regions = m.Regions.Where(r => r.Contour != index)
                    .Select(r => r.Contour > index ? r with { Contour = r.Contour - 1 } : r).ToArray();
                var rest = m.Contours.Where((_, i) => i != index).ToArray();
                if (m.IsMeshGenerated) MeshGenerator.Generate(m, rest);
                else m.Contours = rest;
            });
        }

        public void Undo()
        {
            if (!CanUndo) return;
            redo.Push(Model);
            Model = undo[undo.Count - 1];
            undo.RemoveAt(undo.Count - 1);
            Changed?.Invoke();
        }

        public void Redo()
        {
            if (!CanRedo) return;
            undo.Add(Model);
            Model = redo.Pop();
            Changed?.Invoke();
        }
    }
}
