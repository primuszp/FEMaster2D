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

        /// <summary>Deletes an outline with its supports and loads.</summary>
        public void RemoveContour(int index)
        {
            Apply(m =>
            {
                m.Conditions = m.Conditions.Where(c => c.Contour != index)
                    .Select(c => c.Contour > index ? c with { Contour = c.Contour - 1 } : c).ToArray();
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
