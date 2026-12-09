using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using Newtonsoft.Json;
using OpenDcs.Core;
using D = Tekla.Structures.Drawing;
using G = Tekla.Structures.Geometry3d;

namespace OpenDcs.Tekla
{
    public sealed partial class Engine
    {
        private sealed class RecoveredOperationException : Exception
        { public RecoveredOperationException(string message, Exception inner) : base(message, inner) { } }
        private sealed class OperationIndex
        { public string Id; public List<string> Keys = new List<string>(); }
        private OperationIndex previousOperation;
        private string IndexPath => Path.Combine(modelPath, "OpenDCS2026", "last-undo-operation.json");
        private void BeginOperation()
        {
            previousOperation = File.Exists(IndexPath) ? JsonFiles.Read<OperationIndex>(IndexPath) : null;
            operationId = Guid.NewGuid().ToString("N");
            // Do not replace the last index until a drawing is about to change.
        }
        private void RecordTarget(string key)
        {
            var index = File.Exists(IndexPath) ? JsonFiles.Read<OperationIndex>(IndexPath) : null;
            if (index == null || index.Id != operationId) index = new OperationIndex { Id = operationId };
            if (!index.Keys.Contains(key)) index.Keys.Add(key);
            JsonFiles.Write(IndexPath, index);
        }
        private void ForgetRolledBackTarget(string key)
        {
            if (!File.Exists(IndexPath)) return;
            var index = JsonFiles.Read<OperationIndex>(IndexPath);
            if (index.Id != operationId) return;
            index.Keys.Remove(key);
            if (index.Keys.Count > 0) JsonFiles.Write(IndexPath, index);
            else if (previousOperation != null) JsonFiles.Write(IndexPath, previousOperation);
            else File.Delete(IndexPath);
        }
        private static void UpgradeHatch(HatchState saved, HatchState current)
        {
            // Versions <=0.2 did not touch scales. Capture these before first patterned fill.
            if (!saved.ScaleX.HasValue) saved.ScaleX = current.ScaleX;
            if (!saved.ScaleY.HasValue) saved.ScaleY = current.ScaleY;
            if (!saved.Angle.HasValue) saved.Angle = current.Angle;
            if (!saved.AutomaticScaling.HasValue) saved.AutomaticScaling = current.AutomaticScaling;
        }
        public void SaveProjectColors(string identity, IList<ColorGroup> groups)
        {
            Connect(); if (string.IsNullOrWhiteSpace(identity) || groups.Count == 0) return;
            var path = Path.Combine(modelPath, "OpenDCS2026", "project-colors.json");
            var colors = File.Exists(path) ? JsonFiles.Read<ProjectColors>(path) : new ProjectColors();
            if (colors == null) throw new InvalidDataException("Project colors file is empty.");
            colors.Remember(identity, groups); JsonFiles.Write(path, colors);
        }
        public void LoadProjectColors(Options options, IList<ColorGroup> groups)
        {
            Connect(); var path = Path.Combine(modelPath, "OpenDCS2026", "project-colors.json");
            if (!File.Exists(path)) return;
            var colors = JsonFiles.Read<ProjectColors>(path);
            if (colors == null) throw new InvalidDataException("Project colors file is empty.");
            colors.Restore(options.ScanIdentity, groups);
        }
        public int SelectGroups(Options options, IList<ColorGroup> groups)
        {
            Connect(); options.Validate(); ResetCache(); var drawing = ActiveWritable(false);
            var names = new HashSet<string>(groups.Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            var selected = new ArrayList();
            foreach (var part in Parts(drawing, options.Views))
            { var data = ReadPart(part, options); if (data != null && names.Contains(data.Key(options.Mode))) selected.Add(part); }
            Check(drawings.GetDrawingObjectSelector().SelectObjects(selected, false), "Tekla could not select the drawing parts.");
            return selected.Count;
        }
        public int SelectLegend()
        {
            Connect(); var drawing = ActiveWritable(false); var journal = store.Read(Key(drawing), drawing.Mark);
            var items = Legend.FindOwned(drawing, journal.LegendIds);
            Check(drawings.GetDrawingObjectSelector().SelectObjects(new ArrayList(items), false), "Tekla could not select the legend.");
            return items.Count;
        }
        private D.Drawing ActiveWritable(bool writable = true)
        {
            var drawing = drawings.GetActiveDrawing();
            if (drawing == null) throw new InvalidOperationException("Open a drawing first.");
            if (writable && drawing.IsLocked) throw new InvalidOperationException("The drawing is locked.");
            return drawing;
        }
        public RunResult UpdateLegend(Options options, IList<ColorGroup> groups, bool pick, CancellationToken token)
        {
            Connect(); options.Validate(); ResetCache(); if (preview != null) UndoPreview();
            var drawing = ActiveWritable(); var journal = store.Read(Key(drawing), drawing.Mark);
            if (!Matches(drawing, options.DrawingType)) throw new InvalidOperationException("Drawing type does not match the filter.");
            G.Point anchor = null;
            if (pick)
            {
                G.Point point; D.ViewBase view;
                try { drawings.GetPicker().PickPoint("Pick the TOP LEFT of the color legend (Esc cancels)", out point, out view); }
                catch (D.PickerInterruptedException) { throw new OperationCanceledException("Legend pick cancelled."); }
                token.ThrowIfCancellationRequested();
                if (Key(ActiveWritable()) != Key(drawing)) throw new InvalidOperationException("Active drawing changed while picking.");
                anchor = D.Tools.DrawingCoordinateConverter.Convert(view, drawing.GetSheet(), point);
            }
            var result = new RunResult();
            var all = Plan(drawing, options, groups, journal, result, token);
            // Legend-only updates must not silently label unapplied row colors as real drawing colors.
            foreach (var change in all)
                if (ColorWriter.NeedsChange(change.Part, change.Group, options, journal.Originals[change.Before.ObjectId]))
                    throw new InvalidOperationException("The table colors differ from the drawing. Preview/Apply them first, then update or place the legend. No part colors were changed.");
            var legendOptions = options.Copy(); legendOptions.AddLegend = true;
            BeginOperation();
            CommitOperation(drawing, journal, new List<Change>(), legendOptions, LegendRows(all, options), token, "Legend", anchor, () => { });
            result.Drawings = 1; result.Messages.Add("Legend updated; part colors unchanged."); return result;
        }
        private void CommitOperation(D.Drawing drawing, DrawingJournal journal, List<Change> changes,
            Options options, IList<ColorGroup> rows, CancellationToken token, string kind, G.Point anchor, Action modify)
        {
            var newLegend = new List<D.DrawingObject>(); var hidden = new List<D.DrawingObject>();
            var oldUndo = journal.Undo; var oldIds = journal.LegendIds.ToList();
            var undo = new DrawingUndo { OperationId = operationId, Kind = kind, Before = changes.Select(c => c.Before).ToList(), BeforeLegend = oldIds };
            // Record exact visible IDs BEFORE hiding them, for restart recovery.
            undo.ShownBefore = Legend.FindOwned(drawing, oldIds).Where(x => x is D.IHideable h && Convert.ToInt32(h.Hideable.IsHidden) == 0).Select(Identity.ObjectId).ToList();
            RecordTarget(journal.DrawingKey); journal.Undo = undo; store.Write(journal);
            try
            {
                modify(); token.ThrowIfCancellationRequested();
                Legend.HideOwned(drawing, oldIds, hidden);
                if (options.AddLegend) Legend.Insert(drawing, options, rows, newLegend, oldIds, token, anchor);
                undo.AfterLegend = newLegend.Select(Identity.ObjectId).ToList();
                undo.After = changes.Select(c => PartColorState.Capture(c.Part, c.Before.ModelId)).ToList();
                store.Write(journal); // recovery metadata exists before native commit/save
                Check(drawing.CommitChanges("Daywalker " + kind), "Drawing commit failed.");
                Check(drawings.SaveActiveDrawing(), "Drawing save failed.");
                undo.Complete = true; journal.LegendIds = undo.AfterLegend.ToList(); store.Write(journal);
            }
            catch (Exception error)
            {
                // If rollback fails, retain the prepared journal and stop the batch on this drawing.
                Rollback(changes, newLegend); Legend.ShowAgain(hidden);
                Check(drawing.CommitChanges("Daywalker rollback"), "Rollback commit failed; use Undo last operation.");
                Check(drawings.SaveActiveDrawing(), "Rollback save failed; use Undo last operation.");
                journal.Undo = oldUndo; journal.LegendIds = oldIds; store.Write(journal); ForgetRolledBackTarget(journal.DrawingKey);
                if (error is OperationCanceledException) throw;
                throw new RecoveredOperationException(error.Message + " (current drawing rolled back)", error);
            }
            CleanupHistory(drawing, oldUndo, journal);
        }
        private void CleanupHistory(D.Drawing drawing, DrawingUndo oldUndo, DrawingJournal current)
        {
            if (oldUndo == null) return;
            var protectedIds = new HashSet<int>(current.LegendIds.Concat(current.Undo?.BeforeLegend ?? new List<int>()));
            var obsolete = oldUndo.BeforeLegend.Where(id => !protectedIds.Contains(id)).ToList();
            if (obsolete.Count == 0) return;
            // Failure here affects hidden historical objects only, not the saved result or undo record.
            try { Legend.DeleteOwned(drawing, obsolete); Check(drawing.CommitChanges("Remove old Daywalker history"), "History cleanup failed."); Check(drawings.SaveActiveDrawing(), "History save failed."); }
            catch (Exception ex) { Program.Log(ex); }
        }
        public BatchPlan InspectBatch(Options options, IList<ColorGroup> groups, CancellationToken token, IProgress<string> progress, bool reset = false)
        {
            Connect(); options.Validate(); ResetCache();
            var plan = new BatchPlan { ModelPath = modelPath, Options = options.Copy() };
            var names = new HashSet<string>(groups.Where(g => !g.Skip).Select(g => g.Key), StringComparer.OrdinalIgnoreCase);
            foreach (var drawing in Targets(options))
            {
                token.ThrowIfCancellationRequested(); progress.Report("Inspecting " + drawing.Mark);
                var row = new DrawingTarget { Key = Key(drawing), Mark = drawing.Mark, Name = drawing.Name, Locked = drawing.IsLocked };
                var current = drawings.GetActiveDrawing();
                if (!row.Locked && current != null && Key(current) == Key(drawing))
                {
                    try { var backups = reset ? store.Read(Key(drawing), drawing.Mark) : null; row.Objects = Parts(drawing, options.Views).Count(p => { if (reset) return backups.Originals.ContainsKey(Identity.ObjectId(p)); var data = ReadPart(p, options); return data != null && names.Contains(data.Key(options.Mode)); }); }
                    catch (Exception ex) { row.Error = "Count unavailable: " + ex.Message; }
                }
                if (!row.Locked && !row.Objects.HasValue && row.Error == null) row.Error = "Closed drawing: parts counted after opening during Apply";
                plan.Targets.Add(row);
            }
            return plan;
        }
        private List<D.Drawing> ResolveTargets(BatchPlan plan, Options options)
        {
            if (plan.ModelPath != modelPath || JsonConvert.SerializeObject(plan.Options) != JsonConvert.SerializeObject(options))
                throw new InvalidOperationException("Scope/options changed. Inspect the batch again.");
            var all = new Dictionary<string, D.Drawing>(); var e = drawings.GetDrawings();
            while (e.MoveNext()) all[Key(e.Current)] = e.Current;
            var result = new List<D.Drawing>();
            foreach (var row in plan.Targets)
            {
                if (!all.TryGetValue(row.Key, out var d) || !Matches(d, options.DrawingType)) throw new InvalidOperationException("A planned drawing is no longer available. Inspect again.");
                result.Add(d);
            }
            return result;
        }
        public RunResult UndoLast(CancellationToken token, IProgress<string> progress)
        {
            Connect(); if (preview != null) UndoPreview();
            if (!File.Exists(IndexPath)) throw new InvalidOperationException("No saved operation is available to undo.");
            var index = JsonFiles.Read<OperationIndex>(IndexPath);
            if (index == null || index.Keys == null || index.Keys.Count == 0) throw new InvalidOperationException("No remaining drawings in the last operation.");
            var all = new Dictionary<string, D.Drawing>(); var iterator = drawings.GetDrawings();
            while (iterator.MoveNext()) all[Key(iterator.Current)] = iterator.Current;
            var original = drawings.GetActiveDrawing(); var result = new RunResult();
            if (original != null) Check(drawings.SaveActiveDrawing(), "Could not save the open drawing before undo.");
            foreach (var key in index.Keys.ToList())
            {
                token.ThrowIfCancellationRequested();
                if (!all.TryGetValue(key, out var d) || d.IsLocked) { result.Failed++; result.Messages.Add(key + ": missing or locked; retained for retry."); continue; }
                var journal = store.Read(key, d.Mark); var undo = journal.Undo;
                if (undo == null || undo.OperationId != index.Id) { index.Keys.Remove(key); JsonFiles.Write(IndexPath, index); continue; }
                progress.Report("Undo " + d.Mark);
                var active = drawings.GetActiveDrawing();
                if (active == null || Key(active) != key) Check(drawings.SetActiveDrawing(d, false), "Could not open undo drawing.");
                var parts = Parts(d, ViewScope.AllViews).ToDictionary(Identity.ObjectId);
                var changes = new List<Change>();
                // Preflight the whole drawing before any restore; external edits are not overwritten.
                foreach (var state in undo.Before)
                {
                    if (!parts.TryGetValue(state.ObjectId, out var part)) throw new InvalidOperationException("Undo object is missing: " + state.ObjectId);
                    var mp = model.SelectModelObject(part.ModelIdentifier) as global::Tekla.Structures.Model.Part;
                    if (mp == null || Id(mp.Identifier) != state.ModelId) throw new InvalidOperationException("Undo model identity mismatch.");
                    var before = PartColorState.Capture(part, state.ModelId);
                    var expected = undo.After.FirstOrDefault(x => x.ObjectId == state.ObjectId);
                    if (!UndoPolicy.CanRestore(undo.Complete, JsonConvert.SerializeObject(state), expected == null ? null : JsonConvert.SerializeObject(expected), JsonConvert.SerializeObject(before)))
                        throw new InvalidOperationException("Colors were edited after Apply in " + d.Mark + ". Undo stopped to preserve those edits.");
                    changes.Add(new Change { Part = part, Before = before });
                }
                try
                {
                    foreach (var state in undo.Before) { token.ThrowIfCancellationRequested(); state.Restore(parts[state.ObjectId]); }
                    Legend.ShowAgain(Legend.FindOwned(d, undo.ShownBefore));
                    Legend.DeleteOwned(d, undo.AfterLegend);
                    Check(d.CommitChanges("Undo last Daywalker operation"), "Undo commit failed."); Check(drawings.SaveActiveDrawing(), "Undo save failed.");
                }
                catch { throw new InvalidOperationException("Undo is incomplete in " + d.Mark + ". Keep it open and retry Undo; the recovery record is retained."); }
                journal.LegendIds = undo.BeforeLegend.ToList(); journal.Undo = null; store.Write(journal);
                index.Keys.Remove(key); JsonFiles.Write(IndexPath, index); result.Drawings++; result.Restored += undo.Before.Count;
            }
            var now = drawings.GetActiveDrawing();
            if (original != null && (now == null || Key(now) != Key(original))) Check(drawings.SetActiveDrawing(original, true), "Could not reopen the original drawing.");
            else if (original == null && now != null) Check(drawings.CloseActiveDrawing(true), "Could not close undo drawing.");
            return result;
        }
    }
}
