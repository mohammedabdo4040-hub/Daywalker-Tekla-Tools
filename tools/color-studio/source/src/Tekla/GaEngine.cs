using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Threading;
using OpenDcs.Core;
using D = Tekla.Structures.Drawing;
using G = Tekla.Structures.Geometry3d;
using M = Tekla.Structures.Model;

namespace OpenDcs.Tekla
{
    /// <summary>
    /// GA / erection drawing tools: read the open drawing per view, find parts that are behind,
    /// cut or outside the view, hide them, switch center lines off, and place part marks at the
    /// middle of the visible parts. Everything it changes is journaled so it can be undone.
    /// Runs on its own STA thread (see GaToolsController); never shares state with the color engine.
    /// </summary>
    public sealed partial class GaEngine
    {
        private readonly M.Model model = new M.Model();
        private readonly D.DrawingHandler drawings = new D.DrawingHandler();
        private string modelPath;
        private List<GaItem> items = new List<GaItem>();
        private string drawingKey;
        public IReadOnlyList<GaItem> Items => items;
        public List<string> Warnings { get; } = new List<string>();
        public string DrawingLabel { get; private set; } = "";
        /// <summary>True when the last read listed one row per assembly (main parts only).</summary>
        public bool AssembliesOnly { get; private set; }

        public string Connect()
        {
            if (!model.GetConnectionStatus() || !drawings.GetConnectionStatus()) throw new InvalidOperationException("Open a model in Tekla Structures 2026 first.");
            var info = model.GetInfo(); modelPath = Path.GetFullPath(info.ModelPath); return info.ModelName;
        }
        public List<ExclusionRule> GetExclusions() { Connect(); return Exclusions.Load(modelPath); }
        public void SaveExclusions(IEnumerable<ExclusionRule> rules) { Connect(); Exclusions.Save(modelPath, rules); }

        private static string Key(D.Drawing drawing)
        {
            var id = Identity.Identifier(drawing);
            return id.GUID == Guid.Empty ? id.ID.ToString(CultureInfo.InvariantCulture) : id.GUID.ToString("N");
        }
        private D.Drawing Active(bool writable)
        {
            var drawing = drawings.GetActiveDrawing();
            if (drawing == null) throw new InvalidOperationException("Open the GA / erection drawing in Tekla first.");
            if (writable && drawing.IsLocked) throw new InvalidOperationException("The drawing is locked.");
            if (drawingKey != null && Key(drawing) != drawingKey) throw new InvalidOperationException("A different drawing is open now. Press Read drawing again.");
            return drawing;
        }

        // ───────────────────────────── Read ─────────────────────────────
        public List<GaItem> Read(bool selectedViewsOnly, bool assembliesOnly, GaClassifyOptions classify, CancellationToken token, IProgress<string> progress)
        {
            Connect(); Warnings.Clear();
            var drawing = drawings.GetActiveDrawing();
            if (drawing == null) throw new InvalidOperationException("Open the GA / erection drawing in Tekla first.");
            drawingKey = Key(drawing); DrawingLabel = drawing.Mark + "  " + drawing.Name;
            if (!(drawing is D.GADrawing)) Warnings.Add("This is not a GA drawing. The tools still work, but they were designed for GA / erection drawings.");
            var rules = Exclusions.Load(modelPath);
            HashSet<int> onlyViews = selectedViewsOnly ? SelectedViewIds() : null;
            if (onlyViews != null && onlyViews.Count == 0) throw new InvalidOperationException("No views selected. Select a view frame (or any object inside the views) in the drawing, or choose All views.");

            // 1) Drawing parts grouped by view
            var byView = new Dictionary<int, List<D.Part>>(); var views = new Dictionary<int, D.View>();
            var e = drawing.GetSheet().GetAllObjects(typeof(D.Part)); int n = 0;
            while (e.MoveNext())
            {
                token.ThrowIfCancellationRequested();
                if (!(e.Current is D.Part part) || !(part.GetView() is D.View view)) continue;
                int vid = Identity.ObjectId(view);
                if (onlyViews != null && !onlyViews.Contains(vid)) continue;
                if (!byView.TryGetValue(vid, out var list)) { byView[vid] = list = new List<D.Part>(); views[vid] = view; }
                list.Add(part);
                if (++n % 200 == 0) progress.Report("Reading drawing parts: " + n + "...");
            }
            if (n == 0) throw new InvalidOperationException("No model parts found in the chosen views.");

            // 2) Model data, once per model part
            var facts = new Dictionary<int, GaItem>(); var modelParts = new Dictionary<int, M.Part>(); int m = 0;
            foreach (var part in byView.Values.SelectMany(x => x))
            {
                token.ThrowIfCancellationRequested();
                int id = part.ModelIdentifier.ID; if (facts.ContainsKey(id)) continue;
                var mp = model.SelectModelObject(part.ModelIdentifier) as M.Part;
                var item = new GaItem { ModelId = id };
                if (mp != null)
                {
                    modelParts[id] = mp;
                    var report = TeklaRead.Report(mp, new[] { "PROFILE", "NAME", "ASSEMBLY_POS", "PART_POS", "TOP_LEVEL" }, new string[0]);
                    item.Profile = Fallback(TeklaRead.Text(report, "PROFILE"), mp.Profile.ProfileString);
                    item.Name = TeklaRead.Text(report, "NAME"); item.Assembly = TeklaRead.Text(report, "ASSEMBLY_POS"); item.PartPosition = TeklaRead.Text(report, "PART_POS");
                    item.Class = mp.Class; item.Material = mp.Material.MaterialString;
                    item.TopLevel = TeklaRead.Text(report, "TOP_LEVEL");
                    item.IsMain = GaApi.IsMainPart(mp, Warnings, out item.AssemblyWeight, out item.AssemblyId);
                    item.Excluded = Exclusions.IsExcluded(rules, item.Facts);
                }
                facts[id] = item;
                if (++m % 100 == 0) progress.Report("Reading model parts: " + m + "...");
            }

            // 3) Existing marks per (view, model part)
            var marked = new HashSet<string>(); slotMarks.Clear(); viewObjects.Clear();
            foreach (var pair in views)
            {
                viewObjects[pair.Key] = pair.Value;
                foreach (var mark in GaApi.MarksIn(pair.Value, Warnings))
                    foreach (int modelId in GaApi.RelatedModelIds(mark))
                    {
                        string slot = pair.Key + ":" + modelId; marked.Add(slot);
                        slotMarks[slot] = slotMarks.TryGetValue(slot, out int c) ? c + 1 : 1;
                    }
            }

            // 4) Geometry per view in that view's display coordinates
            var result = new List<GaItem>(); int v = 0;
            foreach (var pair in byView)
            {
                token.ThrowIfCancellationRequested();
                var view = views[pair.Key]; string label = "View " + (++v);
                progress.Report("Analyzing " + label + " of " + byView.Count + " (" + pair.Value.Count + " parts)...");
                var viewItems = new List<GaItem>();
                foreach (var part in pair.Value)
                {
                    var f = facts[part.ModelIdentifier.ID];
                    viewItems.Add(new GaItem
                    {
                        DrawingId = Identity.ObjectId(part), ModelId = f.ModelId, ViewId = pair.Key, ViewLabel = label,
                        Profile = f.Profile, Name = f.Name, Class = f.Class, Material = f.Material, Assembly = f.Assembly, PartPosition = f.PartPosition,
                        IsMain = f.IsMain, AssemblyId = f.AssemblyId, Excluded = f.Excluded, TopLevel = f.TopLevel, AssemblyWeight = f.AssemblyWeight, HiddenNow = Convert.ToInt32(((D.IHideable)part).Hideable.IsHidden) != 0,
                        HasMark = marked.Contains(pair.Key + ":" + f.ModelId)
                    });
                }
                GaApi.ReadGeometry(model, view, viewItems, modelParts, Warnings, token);
                var box = GaApi.ViewBoxOf(view, Warnings);
                // Secondary parts still take part in the behind/cut test (they can cover other members),
                // but in assembly mode only the main part of each assembly is listed and acted on.
                GaGeometry.Classify(viewItems, box, classify);
                result.AddRange(assembliesOnly ? viewItems.Where(i => i.IsMain && !GaMarkFilter.IsPlate(i.Profile)) : viewItems);
            }
            items = result;
            AssembliesOnly = assembliesOnly;
            if (assembliesOnly && result.Count == 0) Warnings.Add("No assembly main parts found in these views. Choose Read: All parts to list single parts.");
            return result;
        }
        private static string Fallback(string a, string b) => string.IsNullOrWhiteSpace(a) ? b : a;

        private HashSet<int> SelectedViewIds()
        {
            var ids = new HashSet<int>();
            var selected = GaApi.SelectedDrawingObjects(drawings, Warnings);
            foreach (var obj in selected)
            {
                if (obj is D.View view) ids.Add(Identity.ObjectId(view));
                else if (obj.GetView() is D.View parent) ids.Add(Identity.ObjectId(parent));
            }
            return ids;
        }

        // ───────────────────────────── Selection ─────────────────────────────
        private IEnumerable<GaItem> ItemsOf(ISet<string> keys, GaGroupBy by) => items.Where(i => keys.Contains(i.Key(by)));

        public int SelectInDrawing(ISet<string> keys, GaGroupBy by, bool visibleOnly)
        {
            Connect(); var drawing = Active(false);
            var ids = new HashSet<int>(ItemsOf(keys, by).Where(i => !visibleOnly || i.State == GaState.Visible).Select(i => i.DrawingId));
            var list = new ArrayList(); foreach (var p in DrawingParts(drawing, ids)) list.Add(p);
            if (!drawings.GetDrawingObjectSelector().SelectObjects(list, false)) throw new InvalidOperationException("Tekla could not select the drawing parts.");
            return list.Count;
        }

        public int SelectInModel(ISet<string> keys, GaGroupBy by)
        {
            Connect();
            var ids = ItemsOf(keys, by).Select(i => i.ModelId).Distinct().ToList();
            var list = new ArrayList();
            foreach (var group in items.Where(i => ids.Contains(i.ModelId)).GroupBy(i => i.ModelId))
            {
                var obj = model.SelectModelObject(new global::Tekla.Structures.Identifier(group.Key));
                if (obj != null) list.Add(obj);
            }
            GaApi.SelectInModel(list);
            return list.Count;
        }

        private static List<D.Part> DrawingParts(D.Drawing drawing, ISet<int> ids)
        {
            var found = new List<D.Part>(); var e = drawing.GetSheet().GetAllObjects(typeof(D.Part));
            while (e.MoveNext()) if (e.Current is D.Part p && ids.Contains(Identity.ObjectId(p))) found.Add(p);
            return found;
        }

        // ───────────────────────────── Visibility ─────────────────────────────
        public RunResult ApplyVisibility(ISet<string> keys, GaGroupBy by, GaVisibilityOptions o, CancellationToken token, IProgress<string> progress)
        {
            Connect(); var drawing = Active(true); var result = new RunResult(); var journal = ReadJournal(drawing);
            var targets = ItemsOf(keys, by).Concat(o.HideExcluded ? items.Where(i => i.Excluded) : Enumerable.Empty<GaItem>()).Distinct().ToList();
            // Excluded parts are never touched, except by the explicit "Hide excluded parts" option.
            var hide = new HashSet<int>(targets.Where(i => !i.HiddenNow && (i.Excluded ? o.HideExcluded :
                (o.HideBehind && i.State == GaState.Behind) || (o.HideCut && i.State == GaState.Cut) || (o.HideOutside && i.State == GaState.Outside)))
                .Select(i => i.DrawingId));
            var lines = new HashSet<int>((o.CenterLinesOff || o.ReferenceLinesOff) ? targets.Where(i => !i.Excluded).Select(i => i.DrawingId) : Enumerable.Empty<int>());
            var parts = DrawingParts(drawing, new HashSet<int>(hide.Concat(lines)));
            int done = 0;
            foreach (var part in parts)
            {
                token.ThrowIfCancellationRequested(); int id = Identity.ObjectId(part); bool changed = false;
                if (hide.Contains(id))
                {
                    ((D.IHideable)part).Hideable.HideFromDrawing(); changed = true;
                    if (!journal.HiddenIds.Contains(id)) journal.HiddenIds.Add(id);
                    var item = items.FirstOrDefault(i => i.DrawingId == id); if (item != null) item.HiddenNow = true;
                }
                if (lines.Contains(id))
                {
                    var state = GaApi.SetLines(part, o.CenterLinesOff, o.ReferenceLinesOff, Warnings);
                    if (state != null)
                    {
                        changed = true;
                        if (!journal.LineStates.Any(s => s.Id == id)) journal.LineStates.Add(state);
                    }
                }
                if (changed) { if (part.Modify()) result.Colored++; else { result.Failed++; result.Messages.Add("Tekla rejected the change for drawing object " + id); } }
                if (++done % 50 == 0) progress.Report("Updating parts: " + done + "/" + parts.Count + "...");
            }
            WriteJournal(journal);
            if (!drawing.CommitChanges("Daywalker GA visibility")) throw new InvalidOperationException("Tekla could not commit the drawing changes.");
            result.Drawings = 1; result.Messages.Add("Press Read open drawing again to refresh the counts (parts behind the ones you hid may now be visible).");
            result.Messages.Insert(0, hide.Count + " parts hidden, " + (lines.Count > 0 ? lines.Count + " parts with center/reference lines switched off." : "line settings unchanged."));
            result.Messages.AddRange(Warnings.Distinct());
            return result;
        }

        // ───────────────────────────── Marks ─────────────────────────────
        public RunResult CreateMarks(ISet<string> keys, GaGroupBy by, GaMarkOptions o, CancellationToken token, IProgress<string> progress)
        {
            Connect(); var drawing = Active(true); var result = new RunResult(); var journal = ReadJournal(drawing);
            var views = new Dictionary<int, D.View>(); var sheet = drawing.GetSheet().GetAllObjects(typeof(D.Part));
            var partsById = new Dictionary<int, D.Part>();
            while (sheet.MoveNext()) if (sheet.Current is D.Part p && p.GetView() is D.View view) { partsById[Identity.ObjectId(p)] = p; views[Identity.ObjectId(view)] = view; }

            // One mark per model part per view, or with "main parts only" one mark per assembly per view
            // (placed on its main part), on visible parts only.
            bool perAssembly = o.MainPartsOnly;
            var asmOf = new Dictionary<int, int>(); foreach (var i in items) if (i.AssemblyId != 0) asmOf[i.ModelId] = i.AssemblyId;
            string SlotOf(int viewId, int modelId) => perAssembly && asmOf.TryGetValue(modelId, out int a) ? viewId + ":A" + a : viewId + ":" + modelId;
            var wanted = ItemsOf(keys, by).Where(i => !i.Excluded && (!o.MainPartsOnly || i.IsMain)).ToList();
            int small = wanted.Count; wanted = wanted.Where(i => !views.ContainsKey(i.ViewId) || GaMarkFilter.Worth(i, o, GaStyle.Scale(views[i.ViewId], Warnings))).ToList(); small -= wanted.Count;
            int ruled = wanted.Count; wanted = wanted.Where(i => !(o.RuleFor(i)?.Skip ?? false)).ToList(); ruled -= wanted.Count;
            var targets = wanted.Where(i => !i.HiddenNow && i.State == GaState.Visible)
                .GroupBy(i => SlotOf(i.ViewId, i.ModelId)).Select(g => g.First()).ToList();
            int notVisible = wanted.GroupBy(i => SlotOf(i.ViewId, i.ModelId)).Count(g => !g.Any(i => !i.HiddenNow && i.State == GaState.Visible));
            var targetSlots = new HashSet<string>(targets.Select(i => SlotOf(i.ViewId, i.ModelId)));
            var badSlots = new HashSet<string>(items.Where(i => i.Excluded || i.HiddenNow || i.State == GaState.Behind || i.State == GaState.Cut || i.State == GaState.Outside)
                .Select(i => i.ViewId + ":" + i.ModelId));

            // Existing marks: delete on hidden/excluded parts, and optionally on targets being replaced.
            var existing = new HashSet<string>(); int deleted = 0;
            foreach (var pair in views)
                foreach (var mark in GaApi.MarksIn(pair.Value, Warnings))
                    foreach (int modelId in GaApi.RelatedModelIds(mark))
                    {
                        string partSlot = pair.Key + ":" + modelId, slot = SlotOf(pair.Key, modelId);
                        bool removeBad = o.DeleteMarksOfHiddenParts && badSlots.Contains(partSlot) && !targetSlots.Contains(slot);
                        bool replace = o.Existing == GaExisting.Replace && targetSlots.Contains(slot);
                        if (removeBad || replace) { if (mark.Delete()) deleted++; break; }
                        existing.Add(slot);
                    }

            int made = 0, skipped = 0; var newMarks = new List<PlacedMark>();
            var spots = new Dictionary<GaItem, (double t, int side)>();
            // stagger neighbours within one view and one rule (members under different rules keep their own spot)
            foreach (var g in targets.GroupBy(i => i.ViewId + "|" + (o.RuleFor(i)?.ToString() ?? "")))
            {
                var first = o.For(g.First());
                foreach (var kv in GaGeometry.Stagger(g.ToList(), first.Along, first.Side, o.Stagger)) spots[kv.Key] = kv.Value;
            }
            foreach (var item in targets)
            {
                token.ThrowIfCancellationRequested();
                string slot = SlotOf(item.ViewId, item.ModelId);
                if (existing.Contains(slot)) { skipped++; continue; }
                if (!partsById.TryGetValue(item.DrawingId, out var part)) { result.Failed++; continue; }
                // Try the chosen settings first. If Tekla rejects the mark, drop one thing at a time
                // (text -> style -> placement) so the member still gets a mark, and record what Tekla refused.
                D.Mark placed = null; string lastError = null, firstError = null; Attempt usedAttempt = null;
                var eo = o.For(item);
                foreach (var at in Attempts(eo))
                {
                    token.ThrowIfCancellationRequested();
                    try
                    {
                        var mark = GaApi.NewMark(part, at.File ? eo.AttributesFile : null, Warnings);
                        if (at.Content != GaMarkContent.File) GaStyle.Content(mark, at.Content, eo.Style, Warnings);
                        if (at.Style) GaStyle.Apply(mark, eo.Style, Warnings);
                        if (at.Place) GaApi.Place(mark, item, eo, GaStyle.Scale(views[item.ViewId], Warnings), Warnings, spots.TryGetValue(item, out var sp) ? sp : (eo.Along, eo.Side));
                        else GaApi.PlainAt(mark, item);
                        if (!mark.Insert()) { lastError = "Tekla rejected the mark"; firstError = firstError ?? lastError; continue; }
                        placed = mark; usedAttempt = at;
                        if (at.Style || at.Content != GaMarkContent.File)
                            try { if ((at.Content != GaMarkContent.File && GaStyle.Content(mark, at.Content, eo.Style, Warnings)) | (at.Style && GaStyle.Apply(mark, eo.Style, Warnings))) mark.Modify(); }
                            catch (Exception ex2) when (!(ex2 is OperationCanceledException)) { GaStyle.Note(Warnings, "A mark was created but its style could not be re-applied (" + Explain(ex2) + ")."); }
                        break;
                    }
                    catch (Exception ex) when (!(ex is OperationCanceledException)) { lastError = Explain(ex); firstError = firstError ?? lastError; }
                }
                if (placed != null && usedAttempt != null && usedAttempt.Step > 0)
                    GaStyle.Note(Warnings, "Tekla refused the first settings (" + firstError + "). Marks were created with: " + usedAttempt.Label + ". This means Tekla rejects " + usedAttempt.Blame + ".");
                if (placed == null)
                {
                    result.Failed++;
                    if (result.Failed <= 3) result.Messages.Add(item.Key(by) + ": every fallback was refused. First: " + firstError + (lastError != firstError ? " / last: " + lastError : ""));
                }
                else
                {
                    journal.CreatedMarkIds.Add(Identity.ObjectId(placed)); item.HasMark = true; made++;
                    newMarks.Add(new PlacedMark { Mark = placed, Item = item });
                }
                if ((made + skipped) % 25 == 0) progress.Report("Marks: " + made + " created, " + skipped + " already marked...");
            }
            int moved = 0, crowded = 0;
            if (o.AvoidOverlaps && newMarks.Count > 0) { progress.Report("Checking marks for overlaps..."); SpreadMarks(views, newMarks, o, ref moved, ref crowded, token); }
            journal.DeletedMarks += deleted;
            WriteJournal(journal);
            if (moved > 0 || crowded > 0) result.Messages.Add(moved + " marks moved to avoid overlaps" + (crowded > 0 ? ", " + crowded + " still crowded (no free spot nearby)." : "."));
            if (!drawing.CommitChanges("Daywalker GA marks")) throw new InvalidOperationException("Tekla could not commit the marks.");
            result.Colored = made; result.Skipped = skipped; result.Drawings = 1;
            string unit = perAssembly ? "assemblies" : "parts";
            result.Messages.Insert(0, made + " marks created, " + skipped + " " + unit + " already had a mark, " + deleted + " marks removed from hidden/excluded parts.");
            if (ruled > 0) result.Messages.Add(ruled + " " + unit + " skipped by a 'no mark' rule.");
            if (small > 0) result.Messages.Add(small + " plates / very short members skipped (option 'Skip plates and short members').");
            if (notVisible > 0) result.Messages.Add(notVisible + " " + unit + " not marked because " + (perAssembly ? "their main part" : "the part") + " is behind, cut, outside or hidden in that view.");
            if (deleted > 0) result.Messages.Add("Deleted marks cannot be restored by Undo GA changes. Use Tekla's own undo or re-run Create marks.");
            result.Messages.AddRange(Warnings.Distinct());
            return result;
        }
        private sealed class Attempt { public int Step; public GaMarkContent Content; public bool Style, Place, File = true; public string Label, Blame; }
        private static IEnumerable<Attempt> Attempts(GaMarkOptions o)
        {
            int step = 0; var list = new List<Attempt>();
            foreach (var c in ContentLadder(o.Content))
                list.Add(new Attempt { Step = step++, Content = c, Style = true, Place = true, Label = Describe(c) + " + your style + your placement", Blame = c == o.Content ? "" : "the mark text '" + Describe(o.Content) + "'" });
            list.Add(new Attempt { Step = step++, Content = GaMarkContent.File, Style = false, Place = true, Label = "properties file text, NO style, your placement", Blame = "the style (text height / font / color / frame)" });
            list.Add(new Attempt { Step = step++, Content = GaMarkContent.File, Style = false, Place = false, Label = "properties file only, plain placing at the part middle", Blame = "the placement (along part / leader)" });
            list.Add(new Attempt { Step = step++, Content = GaMarkContent.File, Style = false, Place = false, File = false, Label = "Tekla's built-in mark settings, plain placing", Blame = "the mark properties file '" + o.AttributesFile + "'" });
            return list;
        }
        internal static IEnumerable<GaMarkContent> ContentLadder(GaMarkContent first)
        {
            var order = new[] { first, GaMarkContent.AssemblyAndProfile, GaMarkContent.AssemblyOnly, GaMarkContent.File };
            return order.Distinct();
        }
        internal static string Describe(GaMarkContent c) =>
            c == GaMarkContent.AssemblyOverProfile ? "assembly mark over profile" : c == GaMarkContent.AssemblyAndProfile ? "assembly mark + profile" : c == GaMarkContent.AssemblyOnly ? "assembly mark only" : "properties file text";
        private static string Explain(Exception ex) =>
            ex is MissingMethodException || ex is MissingMemberException || ex is TypeLoadException
                ? "this Tekla version does not expose the expected mark API (" + ex.Message + "). Please send this message to the developer."
                : ex.Message;

        // ───────────────────────────── Undo ─────────────────────────────
        public RunResult Undo(CancellationToken token)
        {
            Connect(); var drawing = Active(true); var journal = ReadJournal(drawing); var result = new RunResult();
            var ids = new HashSet<int>(journal.HiddenIds.Concat(journal.LineStates.Select(s => s.Id)));
            foreach (var part in DrawingParts(drawing, ids))
            {
                token.ThrowIfCancellationRequested(); int id = Identity.ObjectId(part);
                if (journal.HiddenIds.Contains(id)) ((D.IHideable)part).Hideable.ShowInDrawing();
                var state = journal.LineStates.FirstOrDefault(s => s.Id == id);
                if (state != null) GaApi.RestoreLines(part, state, Warnings);
                if (part.Modify()) result.Restored++; else result.Failed++;
            }
            var markIds = new HashSet<int>(journal.CreatedMarkIds); int removed = 0;
            var e = drawing.GetSheet().GetAllObjects(typeof(D.Mark));
            var toDelete = new List<D.DrawingObject>();
            while (e.MoveNext()) if (e.Current is D.DrawingObject d && markIds.Contains(Identity.ObjectId(d))) toDelete.Add(d);
            foreach (var mark in toDelete) if (mark.Delete()) removed++;
            int texts = DeleteCreatedTexts(drawing, journal);
            if (!drawing.CommitChanges("Undo Daywalker GA changes")) throw new InvalidOperationException("Tekla could not commit the undo.");
            File.Delete(JournalPath(journal.DrawingKey));
            foreach (var item in items) { if (journal.HiddenIds.Contains(item.DrawingId)) item.HiddenNow = false; }
            result.Drawings = 1;
            result.Messages.Add(result.Restored + " parts shown again / lines restored, " + removed + " marks and " + texts + " level/table objects created by GA Tools removed.");
            return result;
        }

        private string JournalPath(string key) => Path.Combine(modelPath, "OpenDCS2026", "ga-journal", key + ".json");
        private GaJournal ReadJournal(D.Drawing drawing)
        {
            string key = Key(drawing), path = JournalPath(key);
            var journal = File.Exists(path) ? JsonFiles.Read<GaJournal>(path) : null;
            return journal ?? new GaJournal { DrawingKey = key, DrawingMark = drawing.Mark };
        }
        private void WriteJournal(GaJournal journal) => JsonFiles.Write(JournalPath(journal.DrawingKey), journal);
    }

    /// <summary>
    /// Tekla calls first used in 0.6 for GA Tools. Each is isolated (NoInlining) so an API that does not
    /// match this Tekla installation fails in one place with a readable message instead of crashing the tool.
    /// </summary>
    internal static class GaApi
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static bool IsMainPart(M.Part part, List<string> warnings, out double assemblyWeight, out int assemblyId)
        {
            assemblyWeight = 0; assemblyId = 0;
            var assembly = part.GetAssembly();
            if (assembly != null) { try { assemblyId = IdOf(assembly); } catch (Exception) { } }
            if (assembly != null) { double w = 0; if (assembly.GetReportProperty("WEIGHT", ref w)) assemblyWeight = w; }
            try { return assembly == null || IsMainCore(assembly, part); }
            catch (Exception ex) { Warn(warnings, "Main-part detection unavailable (" + ex.GetType().Name + "); every part is treated as main."); return true; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int IdOf(M.Assembly assembly) => ((M.ModelObject)assembly).Identifier.ID;
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static bool IsMainCore(M.Assembly assembly, M.Part part)
        {
            var main = assembly.GetMainPart() as M.ModelObject;
            return main == null || main.Identifier.ID == part.Identifier.ID;
        }

        public static List<D.DrawingObject> MarksIn(D.View view, List<string> warnings)
        {
            var list = new List<D.DrawingObject>();
            try { var e = view.GetAllObjects(typeof(D.Mark)); while (e.MoveNext()) if (e.Current is D.DrawingObject d) list.Add(d); }
            catch (Exception ex) { Warn(warnings, "Existing marks could not be read (" + ex.GetType().Name + ")."); }
            return list;
        }

        public static IEnumerable<int> RelatedModelIds(D.DrawingObject mark)
        {
            var ids = new List<int>();
            try { RelatedCore(mark, ids); } catch (Exception) { }
            return ids;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RelatedCore(D.DrawingObject mark, List<int> ids)
        {
            var e = mark.GetRelatedObjects();
            while (e.MoveNext()) if (e.Current is D.ModelObject mo) ids.Add(mo.ModelIdentifier.ID);
        }

        public static List<D.DrawingObject> SelectedDrawingObjects(D.DrawingHandler drawings, List<string> warnings)
        {
            var list = new List<D.DrawingObject>();
            try { SelectedCore(drawings, list); }
            catch (Exception ex) { Warn(warnings, "Selected views could not be read (" + ex.GetType().Name + ")."); }
            return list;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SelectedCore(D.DrawingHandler drawings, List<D.DrawingObject> list)
        {
            var e = drawings.GetDrawingObjectSelector().GetSelected();
            while (e.MoveNext()) if (e.Current is D.DrawingObject d) list.Add(d);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public static void SelectInModel(ArrayList objects)
        {
            if (!new M.UI.ModelObjectSelector().Select(objects)) throw new InvalidOperationException("Tekla could not select the parts in the model.");
        }

        /// <summary>Reads solids in the view's display coordinates: box, silhouette hull and axis.</summary>
        public static void ReadGeometry(M.Model model, D.View view, List<GaItem> viewItems, Dictionary<int, M.Part> parts, List<string> warnings, CancellationToken token)
        {
            object original = null;
            try { original = SetPlane(model, view); }
            catch (Exception ex) { Warn(warnings, "View geometry unavailable (" + ex.GetType().Name + ": " + ex.Message + "). Behind/cut detection is off."); return; }
            try
            {
                var cache = new Dictionary<int, GaItem>();
                foreach (var item in viewItems)
                {
                    token.ThrowIfCancellationRequested();
                    if (cache.TryGetValue(item.ModelId, out var done)) { CopyGeometry(done, item); continue; }
                    if (!parts.TryGetValue(item.ModelId, out var part)) continue;
                    try { ReadSolid(part, item, warnings); } catch (Exception ex) { Warn(warnings, "Some part geometry could not be read (" + ex.GetType().Name + ")."); }
                    cache[item.ModelId] = item;
                }
            }
            finally { try { RestorePlane(model, original); } catch (Exception) { Warn(warnings, "Could not restore the model work plane; check it in Tekla."); } }
        }
        private static void CopyGeometry(GaItem from, GaItem to)
        {
            to.MinX = from.MinX; to.MinY = from.MinY; to.MinZ = from.MinZ; to.MaxX = from.MaxX; to.MaxY = from.MaxY; to.MaxZ = from.MaxZ;
            to.HasGeometry = from.HasGeometry; to.Hull = from.Hull; to.AxisStart = from.AxisStart; to.AxisEnd = from.AxisEnd; to.HasAxis = from.HasAxis;
            to.AxisStartZ = from.AxisStartZ; to.AxisEndZ = from.AxisEndZ;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static object SetPlane(M.Model model, D.View view)
        {
            var handler = model.GetWorkPlaneHandler();
            var original = handler.GetCurrentTransformationPlane();
            if (!handler.SetCurrentTransformationPlane(new M.TransformationPlane(view.DisplayCoordinateSystem)))
                throw new InvalidOperationException("Tekla refused the view work plane.");
            return original;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RestorePlane(M.Model model, object original)
        {
            var plane = original as M.TransformationPlane ?? new M.TransformationPlane();
            model.GetWorkPlaneHandler().SetCurrentTransformationPlane(plane);
        }
        // Each new Tekla call lives in its own method: if one is missing in this Tekla build,
        // only that piece falls back (the JIT fails per method, not per call).
        private static void ReadSolid(M.Part part, GaItem item, List<string> warnings)
        {
            var solid = SolidOf(part); if (solid == null) return;
            BoxOf(solid, item);
            try { AxisOf(part, item); }
            catch (Exception) { Warn(warnings, "Part center lines unavailable; marks use the middle of the part box."); }
            try { item.Hull = GaGeometry.ConvexHull(Vertices(solid)); }
            catch (Exception ex) { item.Hull = GaGeometry.Band(item); Warn(warnings, "Exact part outlines unavailable (" + ex.GetType().Name + ": " + ex.Message + "); member outlines estimated from their axis and width."); }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static M.Solid SolidOf(M.Part part) => part.GetSolid();
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void BoxOf(M.Solid solid, GaItem item)
        {
            G.Point min = solid.MinimumPoint, max = solid.MaximumPoint;
            if ((object)min == null || (object)max == null) return;
            item.MinX = Math.Min(min.X, max.X); item.MinY = Math.Min(min.Y, max.Y); item.MinZ = Math.Min(min.Z, max.Z);
            item.MaxX = Math.Max(min.X, max.X); item.MaxY = Math.Max(min.Y, max.Y); item.MaxZ = Math.Max(min.Z, max.Z); item.HasGeometry = true;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AxisOf(M.Part part, GaItem item)
        {
            var line = part.GetCenterLine(false);
            if (line != null && line.Count >= 2 && line[0] is G.Point a && line[line.Count - 1] is G.Point b)
            { item.AxisStart = new P2(a.X, a.Y); item.AxisEnd = new P2(b.X, b.Y); item.AxisStartZ = a.Z; item.AxisEndZ = b.Z; item.HasAxis = true; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static List<P2> Vertices(M.Solid solid)
        {
            var pts = new List<P2>();
            IEnumerator faces = solid.GetFaceEnumerator();
            while (faces.MoveNext())
            {
                if (!(faces.Current is global::Tekla.Structures.Solid.Face face)) continue;
                IEnumerator loops = face.GetLoopEnumerator();
                while (loops.MoveNext())
                {
                    if (!(loops.Current is global::Tekla.Structures.Solid.Loop loop)) continue;
                    IEnumerator vertices = loop.GetVertexEnumerator();
                    while (vertices.MoveNext()) if (vertices.Current is G.Point p) pts.Add(new P2(p.X, p.Y));
                }
            }
            if (pts.Count < 3) throw new InvalidOperationException("No vertices.");
            return pts;
        }

        public static ViewBox ViewBoxOf(D.View view, List<string> warnings)
        {
            try { return BoxCore(view); }
            catch (Exception ex) { Warn(warnings, "View depth limits unavailable (" + ex.GetType().Name + "); Cut/Outside detection is off."); return null; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static ViewBox BoxCore(D.View view)
        {
            var box = view.RestrictionBox; if (box == null) return null;
            G.Point a = box.MinPoint, b = box.MaxPoint; if ((object)a == null || (object)b == null) return null;
            return new ViewBox { MinX = Math.Min(a.X, b.X), MinY = Math.Min(a.Y, b.Y), MinZ = Math.Min(a.Z, b.Z), MaxX = Math.Max(a.X, b.X), MaxY = Math.Max(a.Y, b.Y), MaxZ = Math.Max(a.Z, b.Z) };
        }

        public static GaLineState SetLines(D.Part part, bool centerOff, bool referenceOff, List<string> warnings)
        {
            try { return LinesCore(part, centerOff, referenceOff); }
            catch (Exception ex) { Warn(warnings, "Center/reference line switches unavailable in this Tekla version (" + ex.GetType().Name + ")."); return null; }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static GaLineState LinesCore(D.Part part, bool centerOff, bool referenceOff)
        {
            var a = part.Attributes; var state = new GaLineState { Id = Identity.ObjectId(part) };
            if (centerOff) { state.Center = a.DrawCenterLine; a.DrawCenterLine = false; }
            if (referenceOff) { state.Reference = a.DrawReferenceLine; a.DrawReferenceLine = false; }
            part.Attributes = a; return state;
        }
        public static void RestoreLines(D.Part part, GaLineState state, List<string> warnings)
        {
            try { RestoreLinesCore(part, state); } catch (Exception ex) { Warn(warnings, "Line settings could not be restored (" + ex.GetType().Name + ")."); }
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void RestoreLinesCore(D.Part part, GaLineState state)
        {
            var a = part.Attributes;
            if (state.Center.HasValue) a.DrawCenterLine = state.Center.Value;
            if (state.Reference.HasValue) a.DrawReferenceLine = state.Reference.Value;
            part.Attributes = a;
        }

        /// <summary>New part mark using a saved Tekla mark-properties file (falls back to Tekla's defaults).</summary>
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static D.Mark NewMark(D.Part part, string attributesFile, List<string> warnings)
        {
            var mark = Construct(part);
            if (!string.IsNullOrWhiteSpace(attributesFile) && !attributesFile.Equals("standard", StringComparison.OrdinalIgnoreCase))
            {
                try { ApplyFile(mark, part, attributesFile.Trim()); }
                catch (Exception ex) { Warn(warnings, "Mark properties file '" + attributesFile + "' could not be applied (" + ex.GetType().Name + "); Tekla defaults used."); }
            }
            return mark;
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static D.Mark Construct(D.Part part) => new D.Mark(part);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ApplyFile(D.Mark mark, D.Part part, string file) { mark.Attributes = new D.Mark.MarkAttributes(part, file); }

        /// <summary>Mark at the middle of the visible part: along its axis, horizontal, or with a leader.
        /// If a placing type is not available in this Tekla build, falls back to a plain point placing.</summary>
        public static void Place(D.Mark mark, GaItem item, GaMarkOptions o, double scale, List<string> warnings) => Place(mark, item, o, scale, warnings, (o.Along, o.Side));
        public static void Place(D.Mark mark, GaItem item, GaMarkOptions o, double scale, List<string> warnings, (double t, int side) spot)
        {
            var c = GaGeometry.PointAt(item, spot.t); double offset = o.LeaderOffset * scale; int side = spot.side;
            // side offset: perpendicular to the part axis (or vertical when the part has no axis)
            double nx = 0, ny = 1;
            if (item.HasAxis) { double dx = item.AxisEnd.X - item.AxisStart.X, dy = item.AxisEnd.Y - item.AxisStart.Y, l = Math.Sqrt(dx * dx + dy * dy); if (l > 1e-6) { nx = -dy / l; ny = dx / l; if (ny < 0 || (Math.Abs(ny) < 1e-9 && nx < 0)) { nx = -nx; ny = -ny; } } }
            var insertion = new G.Point(c.X + nx * offset * side, c.Y + ny * offset * side, 0);
            bool leader = o.Placement == GaPlacement.Leader || side != 0;
            double angle = o.Placement == GaPlacement.Horizontal ? 0 : o.TextAngle(item);
            try
            {
                // Point placing (Tekla refuses base-line placing for new marks with "Invalid attributes");
                // the text direction is set by turning the mark.
                if (leader) { WithLeader(mark, new G.Point(c.X, c.Y, 0)); if (side == 0) insertion = new G.Point(c.X + offset * 0.7, c.Y + offset * 0.7, 0); }
                else AtPoint(mark);
                if (Math.Abs(angle) > 0.01) GaStyle.Turn(mark, angle, warnings);
            }
            catch (Exception ex) when (!(ex is OperationCanceledException))
            {
                Warn(warnings, "Mark placing unavailable (" + ex.GetType().Name + "); marks were placed horizontally at the part.");
                AtPoint(mark); insertion = new G.Point(c.X, c.Y, 0);
            }
            SetInsertion(mark, insertion);
        }
        /// <summary>Simplest possible placing: point placing at the middle of the part.</summary>
        public static void PlainAt(D.Mark mark, GaItem item) { AtPoint(mark); var c = item.Center; SetInsertion(mark, new G.Point(c.X, c.Y, 0)); }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AlongAxis(D.Mark mark, GaItem item) =>
            mark.Placing = new D.BaseLinePlacing(new G.Point(item.AxisStart.X, item.AxisStart.Y, 0), new G.Point(item.AxisEnd.X, item.AxisEnd.Y, 0));
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void WithLeader(D.Mark mark, G.Point start) => mark.Placing = new D.LeaderLinePlacing(start);
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void AtPoint(D.Mark mark) => mark.Placing = new D.PointPlacing();
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void SetInsertion(D.Mark mark, G.Point point) => mark.InsertionPoint = point;

        private static void Warn(List<string> warnings, string text) { if (warnings != null && !warnings.Contains(text)) warnings.Add(text); }
    }
}
