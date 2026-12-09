using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using OpenDcs.Core;
using D = Tekla.Structures.Drawing;
using M = Tekla.Structures.Model;

namespace OpenDcs.Tekla
{
    public sealed partial class Engine
    {
        private readonly M.Model model = new M.Model();
        private readonly D.DrawingHandler drawings = new D.DrawingHandler();
        private readonly Dictionary<int, PartData> cache = new Dictionary<int, PartData>();
        private JournalStore store;
        private string operationId;
        private CapturedSelection capturedSelection;
        private string modelPath;
        private PreviewTransaction preview;
        public string ModelName { get; private set; }
        public bool HasPreview => preview != null;
        private sealed class Change
        { public D.Part Part; public PartData Data; public ColorGroup Group; public PartColorState Before; }
        private sealed class PreviewTransaction
        {
            public string DrawingKey;
            public List<Change> Changes;
            public List<D.DrawingObject> NewLegend;
            public List<D.DrawingObject> HiddenLegend;
            public DrawingJournal Journal;
        }
        public string Connect()
        {
            if (!model.GetConnectionStatus() || !drawings.GetConnectionStatus()) throw new InvalidOperationException("Open a model in Tekla Structures 2026 first.");
            var info = model.GetInfo(); string path = Path.GetFullPath(info.ModelPath);
            if (modelPath != null && !string.Equals(modelPath, path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The active model changed. Restart Daywalker Color Studio to avoid applying another model's colors.");
            modelPath = path; ModelName = info.ModelName; store = new JournalStore(path); return ModelName;
        }
        private static string Id(global::Tekla.Structures.Identifier id) => id.GUID == Guid.Empty ? id.ID.ToString(CultureInfo.InvariantCulture) : id.GUID.ToString("N");
        private static string Key(D.Drawing drawing) => Id(Identity.Identifier(drawing));
        private static void Check(bool ok, string message) { if (!ok) throw new InvalidOperationException(message); }
        private static bool Matches(D.Drawing drawing, DrawingKind kind)
        {
            switch (kind)
            {
                case DrawingKind.GA: return drawing is D.GADrawing;
                case DrawingKind.Assembly: return drawing is D.AssemblyDrawing;
                case DrawingKind.CastUnit: return drawing is D.CastUnitDrawing;
                case DrawingKind.SinglePart: return drawing is D.SinglePartDrawing;
                default: return drawing is D.GADrawing || drawing is D.AssemblyDrawing || drawing is D.CastUnitDrawing || drawing is D.SinglePartDrawing;
            }
        }
        private static List<D.Part> Parts(D.Drawing drawing, ViewScope scope)
        {
            var list = new List<D.Part>();
            var e = drawing.GetSheet().GetAllObjects(typeof(D.Part));
            while (e.MoveNext())
            {
                if (!(e.Current is D.Part part)) continue;
                if (scope == ViewScope.ThreeDOnly)
                {
                    var view = part.GetView() as D.View;
                    if (view == null || view.ViewType != D.View.ViewTypes._3DView) continue;
                }
                list.Add(part);
            }
            return list.GroupBy(p => Identity.ObjectId(p)).Select(g => g.First()).ToList();
        }
        private List<ExclusionRule> exclusions = new List<ExclusionRule>();
        /// <summary>Parts skipped by the exclusion list during the last scan/apply.</summary>
        public int LastExcluded { get; private set; }
        private void ResetCache()
        {
            cache.Clear(); LastExcluded = 0;
            exclusions = modelPath == null ? new List<ExclusionRule>() : Exclusions.Load(modelPath);
        }
        public List<ExclusionRule> GetExclusions() { Connect(); return Exclusions.Load(modelPath); }
        public void SaveExclusions(IEnumerable<ExclusionRule> rules) { Connect(); Exclusions.Save(modelPath, rules); }
        // 0.6 model reading:
        //  * Profile comes from the PROFILE report property (what Tekla prints in drawings/reports),
        //    not Profile.ProfileString (what was typed). Typed strings split identical sections into
        //    several rows (e.g. "PL10*150" vs "PL150*10") and contour plates only carried "PL10".
        //  * One batched report call per part instead of 2-3 separate round trips.
        //  * Parts matching the per-model exclusion list (e.g. anchor bolts) are skipped everywhere.
        private PartData ReadPart(M.Part part, Options options)
        {
            if (cache.TryGetValue(part.Identifier.ID, out var existing)) return existing;
            var report = TeklaRead.Report(part, new[] { "PROFILE", "ASSEMBLY_POS", "NAME" }, new[] { "WEIGHT" });
            string typed = part.Profile.ProfileString;
            string profile = TeklaRead.Text(report, "PROFILE");
            var result = new PartData { Id = Id(part.Identifier), Profile = string.IsNullOrWhiteSpace(profile) ? typed : profile,
                Material = part.Material.MaterialString, Class = part.Class, Name = TeklaRead.Text(report, "NAME") };
            result.IsPlate = part is M.ContourPlate || (result.Profile ?? "").StartsWith("PL", StringComparison.OrdinalIgnoreCase)
                || (typed ?? "").StartsWith("PL", StringComparison.OrdinalIgnoreCase);
            if (report.TryGetValue("WEIGHT", out var w) && w is double weight) result.Weight = weight;
            string partAssembly = TeklaRead.Text(report, "ASSEMBLY_POS");
            if (exclusions.Count > 0 && Exclusions.IsExcluded(exclusions, new PartFacts { Profile = result.Profile, Name = result.Name, Class = result.Class, Material = result.Material, Assembly = partAssembly }))
            { LastExcluded++; cache[part.Identifier.ID] = null; return null; }
            if (options.Mode == GroupMode.Phase)
            {
                M.Phase phase; if (part.GetPhase(out phase)) result.Phase = phase.PhaseNumber.ToString(CultureInfo.InvariantCulture);
            }
            if (options.Mode == GroupMode.Assembly)
            {
                if (!string.IsNullOrWhiteSpace(partAssembly)) result.Assembly = partAssembly;
                else
                {
                    var assembly = part.GetAssembly();
                    if (assembly != null)
                    {
                        string position = "";
                        assembly.GetReportProperty("ASSEMBLY_POS", ref position);
                        result.Assembly = string.IsNullOrWhiteSpace(position) ? "(unnumbered) " + Id(assembly.Identifier) : position;
                    }
                }
            }
            if (options.Mode == GroupMode.UDA)
            {
                string s = ""; int i = 0; double d = 0;
                if (part.GetUserProperty(options.Uda, ref s)) result.Uda = s;
                else if (part.GetUserProperty(options.Uda, ref i)) result.Uda = i.ToString(CultureInfo.InvariantCulture);
                else if (part.GetUserProperty(options.Uda, ref d)) result.Uda = d.ToString("G17", CultureInfo.InvariantCulture);
            }
            cache[part.Identifier.ID] = result; return result;
        }
        private PartData ReadPart(D.Part part, Options options)
        {
            if (cache.TryGetValue(part.ModelIdentifier.ID, out var cached)) return cached; // null = excluded
            var modelPart = model.SelectModelObject(part.ModelIdentifier) as M.Part;
            if (modelPart == null) return null;
            return ReadPart(modelPart, options);
        }
        public List<ColorGroup> Scan(Options options, CancellationToken token, IProgress<string> progress)
        {
            Connect(); options.Validate(); ResetCache();
            var parts = new List<PartData>(); int count = 0;
            if (options.ScanFrom == ScanSource.WholeModel)
            {
                // AutoFetch makes Tekla send part data in bulk instead of one round trip per part.
                bool fetch = TeklaRead.SetAutoFetch(true);
                try
                {
                    var e = model.GetModelObjectSelector().GetAllObjectsWithType(new[] { typeof(M.Part) });
                    while (e.MoveNext())
                    {
                        token.ThrowIfCancellationRequested();
                        if (e.Current is M.Part p) { var data = ReadPart(p, options); if (data != null) parts.Add(data); }
                        if (++count % 100 == 0) progress.Report("Scanning model: " + count + " objects...");
                    }
                }
                finally { TeklaRead.SetAutoFetch(fetch); }
            }
            else if (options.ScanFrom == ScanSource.SelectedDrawings)
            {
                parts.AddRange(ScanCaptured(options, token, progress));
            }
            else
            {
                var drawing = drawings.GetActiveDrawing();
                if (drawing == null) throw new InvalidOperationException("No drawing is open. Use Scan from: Captured drawings, or Whole Model.");
                if (!Matches(drawing, options.DrawingType)) throw new InvalidOperationException("The open drawing does not match the drawing type filter.");
                foreach (var p in Parts(drawing, ViewScope.AllViews))
                {
                    token.ThrowIfCancellationRequested(); var data = ReadPart(p, options); if (data != null) parts.Add(data);
                    if (++count % 100 == 0) progress.Report("Scanning drawing: " + count + " objects...");
                }
            }
            return Grouping.Build(parts, options.Mode);
        }
        private List<D.Drawing> Targets(Options options)
        {
            var result = new List<D.Drawing>();
            if (options.Scope == ApplyScope.OpenDrawing)
            {
                var active = drawings.GetActiveDrawing();
                if (active == null) throw new InvalidOperationException("No drawing is open.");
                if (Matches(active, options.DrawingType)) result.Add(active);
            }
            else
            {
                if (options.Scope == ApplyScope.SelectedDrawings) result.AddRange(SelectedTargets(options.DrawingType));
                else
                {
                    var e = drawings.GetDrawings();
                    while (e.MoveNext()) if (Matches(e.Current, options.DrawingType)) result.Add(e.Current);
                }
            }
            if (result.Count == 0) throw new InvalidOperationException("No drawings match the selected scope and drawing type.");
            return result.GroupBy(Key).Select(g => g.First()).ToList();
        }
        private List<Change> Plan(D.Drawing drawing, Options options, IList<ColorGroup> groups, DrawingJournal journal, RunResult result, CancellationToken token)
        {
            if (journal.Undo != null && !journal.Undo.Complete) throw new InvalidOperationException("An interrupted operation needs recovery. Use Undo last operation before applying again.");
            foreach (var group in groups.Where(g => !g.Skip)) ColorWriter.Validate(group);
            var map = groups.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase); var changes = new List<Change>();
            foreach (var p in Parts(drawing, options.Views))
            {
                token.ThrowIfCancellationRequested(); var data = ReadPart(p, options);
                if (data == null || !map.TryGetValue(data.Key(options.Mode), out var group) || group.Skip) { result.Skipped++; continue; }
                var state = PartColorState.Capture(p, data.Id);
                if (journal.Originals.TryGetValue(state.ObjectId, out var saved))
                {
                    if (saved.ModelId != data.Id) throw new InvalidOperationException("A drawing object ID was reused. Reset/reconcile backup before coloring this drawing.");
                    UpgradeHatch(saved.Face, state.Face); UpgradeHatch(saved.SectionFace, state.SectionFace);
                }
                else journal.Originals.Add(state.ObjectId, state);
                changes.Add(new Change { Part = p, Data = data, Group = group, Before = state });
            }
            // The durable preimage is written before the first Modify call.
            store.Write(journal); return changes;
        }
        private static void Rollback(List<Change> changes, IEnumerable<D.DrawingObject> legend)
        {
            var errors = new List<string>();
            foreach (var c in changes)
            {
                try { if (!c.Part.Select()) throw new InvalidOperationException("Object missing: " + c.Before.ObjectId); c.Before.Restore(c.Part); }
                catch (Exception ex) { errors.Add(ex.Message); }
            }
            foreach (var item in legend) { try { Check(item.Delete(), "Could not remove preview legend."); } catch (Exception ex) { errors.Add(ex.Message); } }
            if (errors.Count > 0) throw new InvalidOperationException("Rollback incomplete. Keep this drawing open. Backups are in OpenDCS2026/color-backups.\n" + string.Join("\n", errors));
        }
        public RunResult Preview(Options options, IList<ColorGroup> groups, CancellationToken token, IProgress<string> progress)
        {
            Connect(); options.Validate(); ResetCache();
            if (preview != null) UndoPreview();
            if (options.Scope == ApplyScope.SelectedDrawings) SelectedTargets(options.DrawingType);
            SaveProjectColors(options.ScanIdentity, groups);
            var drawing = drawings.GetActiveDrawing();
            if (drawing == null || !Matches(drawing, options.DrawingType)) throw new InvalidOperationException("Open a drawing that matches the selected drawing type.");
            if (drawing.IsLocked) throw new InvalidOperationException("The drawing is locked.");
            var result = new RunResult(); var journal = store.Read(Key(drawing), drawing.Mark, true);
            var all = Plan(drawing, options, groups, journal, result, token);
            var changes = all.Where(c => !options.ChangesOnly || ColorWriter.NeedsChange(c.Part, c.Group, options, journal.Originals[c.Before.ObjectId])).ToList();
            result.Skipped += all.Count - changes.Count;
            var newLegend = new List<D.DrawingObject>();
            var hiddenLegend = new List<D.DrawingObject>();
            try
            {
                Legend.HideOwned(drawing, journal.LegendIds, hiddenLegend);
                int n = 0;
                foreach (var c in changes)
                {
                    token.ThrowIfCancellationRequested();
                    ColorWriter.Apply(c.Part, c.Group, options, journal.Originals[c.Before.ObjectId]); result.Colored++;
                    if (++n % 50 == 0) progress.Report($"Preview: {n}/{changes.Count} parts...");
                }
                if (options.AddLegend) Legend.Insert(drawing, options, LegendRows(all, options), newLegend, journal.LegendIds, token);
                Check(drawing.CommitChanges("OpenDCS preview"), "Tekla could not commit the preview.");
                preview = new PreviewTransaction { DrawingKey = Key(drawing), Changes = changes, NewLegend = newLegend, HiddenLegend = hiddenLegend, Journal = journal };
                result.Drawings = 1; return result;
            }
            catch { Rollback(changes, newLegend); Legend.ShowAgain(hiddenLegend); Check(drawing.CommitChanges("OpenDCS rollback"), "Rollback commit failed."); throw; }
        }
        public void UndoPreview()
        {
            if (preview == null) return;
            Connect(); var drawing = drawings.GetActiveDrawing();
            if (drawing == null || Key(drawing) != preview.DrawingKey) throw new InvalidOperationException("Reopen the previewed drawing before undoing its preview.");
            Rollback(preview.Changes, preview.NewLegend);
            Legend.ShowAgain(preview.HiddenLegend);
            Check(drawing.CommitChanges("Undo OpenDCS preview"), "Preview undo commit failed."); preview = null;
        }
        public void KeepPreview()
        {
            if (preview == null) return;
            Connect(); var drawing = drawings.GetActiveDrawing();
            if (drawing == null || Key(drawing) != preview.DrawingKey) throw new InvalidOperationException("Reopen the previewed drawing first.");
            BeginOperation();
            var j = preview.Journal;
            var undo = new DrawingUndo { OperationId = operationId, Kind = "Kept preview", Complete = false,
                Before = preview.Changes.Select(c => c.Before).ToList(),
                After = preview.Changes.Select(c => PartColorState.Capture(c.Part, c.Data.Id)).ToList(),
                BeforeLegend = j.LegendIds.ToList(), AfterLegend = preview.NewLegend.Select(Identity.ObjectId).ToList(),
                ShownBefore = preview.HiddenLegend.Select(Identity.ObjectId).ToList() };
            RecordTarget(j.DrawingKey);
            var oldUndo = j.Undo; j.Undo = undo; j.LegendIds = undo.AfterLegend.ToList();
            store.Write(j);
            Check(drawing.CommitChanges("Keep OpenDCS preview"), "Preview commit failed.");
            Check(drawings.SaveActiveDrawing(), "Preview save failed. Undo last operation can restore it.");
            undo.Complete = true; store.Write(j);
            CleanupHistory(drawing, oldUndo, j); preview = null;
        }
        private static List<ColorGroup> LegendRows(List<Change> changes, Options options)
        {
            return changes.Where(c => LegendStyle.HasColor(c.Group, options) && (!options.SkipPlatesInLegend || !c.Data.IsPlate))
                .GroupBy(c => c.Group.Key, StringComparer.OrdinalIgnoreCase).Select(g =>
                {
                    var row = g.First().Group.Copy(); row.Count = g.Select(c => c.Data.Id).Distinct().Count(); return row;
                }).OrderBy(g => g.Key, StringComparer.OrdinalIgnoreCase).ToList();
        }
        public RunResult Apply(Options options, IList<ColorGroup> groups, CancellationToken token, IProgress<string> progress, bool reset = false, BatchPlan approved = null)
        {
            Connect(); options.Validate(); ResetCache();
            if (preview != null) UndoPreview();
            // Resolve the captured list before activating any drawing; never reread the live selection during execution.
            var targets = approved == null ? Targets(options) : ResolveTargets(approved, options); var original = drawings.GetActiveDrawing(); var result = new RunResult();
            if (original != null && options.Scope != ApplyScope.OpenDrawing) Check(drawings.SaveActiveDrawing(), "Could not save the open drawing before batch operation.");
            if (!reset) { SaveProjectColors(options.ScanIdentity, groups); BeginOperation(); }
            store.ArchivedConflicts.Clear();
            bool finished = false; int targetNumber = 0;
            try
            {
                foreach (var drawing in targets)
                {
                    token.ThrowIfCancellationRequested();
                    progress.Report($"Drawing {++targetNumber}/{targets.Count}: {drawing.Mark} {drawing.Name}");
                    if (drawing.IsLocked) { result.Failed++; result.Messages.Add(drawing.Mark + ": locked; unchanged."); continue; }
                    D.Drawing activeDrawing;
                    try { activeDrawing = ActivateTarget(drawing, false); }
                    catch (Exception ex) { result.Failed++; result.Messages.Add(drawing.Mark + ": " + DescribeDrawingFailure(ex)); continue; }
                    var journal = store.Read(Key(activeDrawing), activeDrawing.Mark, !reset);
                    try
                    {
                        if (reset) ResetCurrent(activeDrawing, journal, options.Views, result, token);
                        else ApplyCurrent(activeDrawing, journal, options, groups, result, token, progress);
                        result.Drawings++; result.Messages.Add(drawing.Mark + ": saved successfully.");
                        if (options.Scope != ApplyScope.OpenDrawing) Check(drawings.CloseActiveDrawing(true), "Could not close the saved drawing " + drawing.Mark);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (RecoveredOperationException ex) { result.Failed++; result.Messages.Add(drawing.Mark + ": " + ex.Message); }
                }
                finished = true;
            }
            catch (Exception ex) { result.Messages.Add("Stopped: " + ex.Message); throw; }
            finally
            {
                result.Messages.AddRange(store.ArchivedConflicts);
                JsonFiles.Write(Path.Combine(modelPath, "OpenDCS2026", "last-operation.json"), result);
                // On an exception keep the current drawing available for inspection;
                // never navigate away from a potentially incomplete rollback.
                if (finished)
                {
                    var active = drawings.GetActiveDrawing();
                    if (original != null && (active == null || Key(active) != Key(original))) ActivateTarget(original, true);
                    else if (original == null && active != null) Check(drawings.CloseActiveDrawing(true), "Could not close the processed drawing.");
                }
            }
            return result;
        }
        public object CaptureActiveState()
        {
            Connect(); var drawing = drawings.GetActiveDrawing();
            if (drawing == null) throw new InvalidOperationException("Open the drawing to capture.");
            var states = new List<PartColorState>();
            foreach (var part in Parts(drawing, ViewScope.AllViews))
            {
                var modelPart = model.SelectModelObject(part.ModelIdentifier) as M.Part;
                if (modelPart != null) states.Add(PartColorState.Capture(part, Id(modelPart.Identifier)));
            }
            return new { CapturedAt = DateTime.UtcNow, Model = ModelName, DrawingKey = Key(drawing), drawing.Mark, drawing.Name,
                DrawingApi = typeof(D.Drawing).Assembly.FullName, PartCount = states.Count, Parts = states };
        }
        private void ApplyCurrent(D.Drawing drawing, DrawingJournal journal, Options options, IList<ColorGroup> groups, RunResult result, CancellationToken token, IProgress<string> progress)
        {
            var all = Plan(drawing, options, groups, journal, result, token);
            var changes = all.Where(c => !options.ChangesOnly || ColorWriter.NeedsChange(c.Part, c.Group, options, journal.Originals[c.Before.ObjectId])).ToList();
            result.Skipped += all.Count - changes.Count;
            CommitOperation(drawing, journal, changes, options, LegendRows(all, options), token, "Apply", null, () =>
            {
                int n = 0;
                foreach (var c in changes)
                {
                    token.ThrowIfCancellationRequested(); ColorWriter.Apply(c.Part, c.Group, options, journal.Originals[c.Before.ObjectId]);
                    if (++n % 100 == 0) progress.Report($"{drawing.Mark}: {n}/{changes.Count} changed parts...");
                }
            });
            result.Colored += changes.Count;
        }

        private void ResetCurrent(D.Drawing drawing, DrawingJournal journal, ViewScope views, RunResult result, CancellationToken token)
        {
            if (journal.Undo != null && !journal.Undo.Complete) throw new InvalidOperationException("Recover the interrupted operation with Undo last operation first.");
            var changes = new List<Change>();
            foreach (var part in Parts(drawing, views))
            {
                token.ThrowIfCancellationRequested();
                if (!journal.Originals.TryGetValue(Identity.ObjectId(part), out var original)) { result.Skipped++; continue; }
                var mp = model.SelectModelObject(part.ModelIdentifier) as M.Part;
                if (mp == null || Id(mp.Identifier) != original.ModelId) { result.Skipped++; continue; }
                changes.Add(new Change { Part = part, Before = PartColorState.Capture(part, original.ModelId) });
            }
            try
            {
                foreach (var c in changes) { token.ThrowIfCancellationRequested(); journal.Originals[Identity.ObjectId(c.Part)].Restore(c.Part); }
                Check(drawing.CommitChanges("Reset OpenDCS colors"), "Reset commit failed.");
                Check(drawings.SaveActiveDrawing(), "Reset save failed.");
            }
            catch { Rollback(changes, new D.DrawingObject[0]); Check(drawing.CommitChanges("Reset rollback"), "Reset rollback failed."); Check(drawings.SaveActiveDrawing(), "Reset rollback save failed."); throw; }
            Legend.DeleteOwned(drawing, journal.LegendIds); journal.LegendIds.Clear();
            if (journal.Undo != null) Legend.DeleteOwned(drawing, journal.Undo.BeforeLegend);
            journal.Undo = null;
            foreach (var c in changes) journal.Originals.Remove(c.Before.ObjectId);
            store.Write(journal); Check(drawing.CommitChanges("Reset OpenDCS legend"), "Reset legend commit failed.");
            Check(drawings.SaveActiveDrawing(), "Reset legend save failed."); result.Restored += changes.Count;
        }
    }
}
