using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading;
using OpenDcs.Core;
using D = Tekla.Structures.Drawing;
using G = Tekla.Structures.Geometry3d;

namespace OpenDcs.Tekla
{
    /// <summary>Erection-drawing helpers added in 0.7: mark style, overlap spreading, pre-issue check,
    /// TOS levels, mark table, presets and batch runs.</summary>
    public sealed partial class GaEngine
    {
        private const string Owner = "DW_GA_TOOLS";
        private readonly Dictionary<string, int> slotMarks = new Dictionary<string, int>();
        private readonly Dictionary<int, D.View> viewObjects = new Dictionary<int, D.View>();
        private List<GaIssue> lastIssues = new List<GaIssue>();
        private sealed class PlacedMark { public D.Mark Mark; public GaItem Item; }

        // ───────────── lists from the real Tekla installation ─────────────
        public static List<string> FrameTypeNames() => Enum.GetNames(typeof(D.FrameTypes)).ToList();
        public static List<string> ColorNames() => Enum.GetNames(typeof(D.DrawingColors)).Where(n => n != "Invisible").ToList();

        // ───────────── overlap spreading ─────────────
        private void SpreadMarks(Dictionary<int, D.View> views, List<PlacedMark> created, GaMarkOptions o, ref int moved, ref int crowded, CancellationToken token)
        {
            foreach (var group in created.GroupBy(m => m.Item.ViewId))
            {
                token.ThrowIfCancellationRequested();
                var view = views[group.Key]; double scale = GaStyle.Scale(view, Warnings), gap = 1.0 * scale;
                var mine = new HashSet<int>(group.Select(m => Identity.ObjectId(m.Mark)));
                var fixedBoxes = new List<Box2>();
                foreach (var other in GaApi.MarksIn(view, Warnings))
                    if (!mine.Contains(Identity.ObjectId(other)) && GaStyle.Bounds(other, out var b)) fixedBoxes.Add(b);
                var list = group.ToList(); var boxes = new List<Box2>(); var dirs = new List<P2>(); var limits = new List<double>(); var usable = new List<PlacedMark>();
                foreach (var m in list)
                {
                    if (!GaStyle.Bounds(m.Mark, out var b)) continue;
                    usable.Add(m); boxes.Add(b);
                    var it = m.Item; dirs.Add(it.HasAxis ? new P2(it.AxisEnd.X - it.AxisStart.X, it.AxisEnd.Y - it.AxisStart.Y) : new P2(1, 0));
                    limits.Add(Math.Max(0, GaGeometry.AxisLength(it) / 2 - Math.Max(b.Width, b.Height) / 2));
                }
                if (usable.Count == 0) { GaStyle.Note(Warnings, "Mark sizes could not be measured; overlap check skipped."); continue; }
                var moves = MarkLayout.Resolve(fixedBoxes, boxes, dirs, gap, 8, limits);
                for (int i = 0; i < usable.Count; i++)
                {
                    var mv = moves[i];
                    if (double.IsNaN(mv.X)) { crowded++; continue; }
                    if (Math.Abs(mv.X) < 1e-6 && Math.Abs(mv.Y) < 1e-6) continue;
                    if (GaStyle.Move(usable[i].Mark, usable[i].Item, mv, dirs[i], Warnings)) moved++;
                }
            }
        }

        // ───────────── restyle / re-place existing marks ─────────────
        public RunResult RestyleMarks(ISet<string> keys, GaGroupBy by, GaMarkOptions o, bool replace, CancellationToken token, IProgress<string> progress)
        {
            Connect(); var drawing = Active(true); var result = new RunResult();
            var bySlot = ItemsOf(keys, by).Where(i => !(o.RuleFor(i)?.Skip ?? false)).GroupBy(i => i.ViewId + ":" + i.ModelId).ToDictionary(g => g.Key, g => g.First());
            var touched = new List<PlacedMark>(); var views = new Dictionary<int, D.View>();
            foreach (var pair in viewObjects)
            {
                token.ThrowIfCancellationRequested(); views[pair.Key] = pair.Value; double scale = GaStyle.Scale(pair.Value, Warnings);
                foreach (var obj in GaApi.MarksIn(pair.Value, Warnings))
                {
                    if (!(obj is D.Mark mark)) continue;
                    var ids = GaApi.RelatedModelIds(mark).ToList();
                    var item = ids.Select(id => bySlot.TryGetValue(pair.Key + ":" + id, out var it) ? it : null).FirstOrDefault(x => x != null);
                    if (item == null) continue;
                    bool ok = false; string lastError = null; var go = o; o = o.For(item);
                    foreach (var kind in o.Content == GaMarkContent.File ? new[] { GaMarkContent.File } : ContentLadder(o.Content))
                    {
                        try
                        {
                            if (kind != GaMarkContent.File) GaStyle.Content(mark, kind, o.Style, Warnings);
                            GaStyle.Apply(mark, o.Style, Warnings);
                            if (replace) GaApi.Place(mark, item, o, scale, Warnings);
                            if (mark.Modify()) { ok = true; if (kind != o.Content) GaStyle.Note(Warnings, "Tekla refused the mark text '" + Describe(o.Content) + "' (" + lastError + "); '" + Describe(kind) + "' was used instead."); break; }
                            lastError = "Tekla rejected the change";
                        }
                        catch (Exception ex) when (!(ex is OperationCanceledException)) { lastError = ex.Message; mark.Select(); }
                    }
                    if (ok) { result.Colored++; touched.Add(new PlacedMark { Mark = mark, Item = item }); }
                    else { result.Failed++; if (result.Failed <= 3) result.Messages.Add(item.Key(by) + ": " + lastError); }
                    o = go;
                    if (result.Colored % 25 == 0) progress.Report("Restyled " + result.Colored + " marks...");
                }
            }
            int moved = 0, crowded = 0;
            if (o.AvoidOverlaps && touched.Count > 0) SpreadMarks(views, touched, o, ref moved, ref crowded, token);
            if (!drawing.CommitChanges("Daywalker GA restyle marks")) throw new InvalidOperationException("Tekla could not commit the marks.");
            result.Drawings = 1;
            result.Messages.Insert(0, result.Colored + " existing marks restyled" + (replace ? " and moved to the part middle" : "") + (moved > 0 ? ", " + moved + " moved apart" : "") + (crowded > 0 ? ", " + crowded + " still crowded" : "") + ".");
            result.Messages.Add("Restyling changes existing Tekla marks; Undo GA changes does not revert it (use Tekla's undo).");
            result.Messages.AddRange(Warnings.Distinct());
            return result;
        }

        // ───────────── arrange marks selected in the drawing ─────────────
        public RunResult ArrangeMarks(GaArrange action, double stepMm, CancellationToken token)
        {
            Connect(); var drawing = Active(true); var result = new RunResult();
            var marks = GaApi.SelectedDrawingObjects(drawings, Warnings).OfType<D.Mark>().ToList();
            if (marks.Count == 0) throw new InvalidOperationException("Select the marks in the drawing first (click / window-select them in Tekla).");
            var lookup = items.GroupBy(i => i.ViewId + ":" + i.ModelId).ToDictionary(g => g.Key, g => g.First());
            GaItem ItemOf(D.Mark m)
            {
                if (!(m.GetView() is D.View v)) return null; int vid = Identity.ObjectId(v);
                foreach (int id in GaApi.RelatedModelIds(m)) if (lookup.TryGetValue(vid + ":" + id, out var it)) return it;
                return null;
            }
            var pts = marks.Select(m => GaStyle.Insertion(m)).ToList();
            bool needsItem = action == GaArrange.ToMember || action == GaArrange.AlongPlus || action == GaArrange.AlongMinus || action == GaArrange.SidePlus || action == GaArrange.SideMinus;
            if (needsItem && items.Count == 0) throw new InvalidOperationException("Press Read open drawing first, so the tool knows the members under the marks.");
            int n = marks.Count, noMember = 0;
            // distribute: order along the main direction of the selection and space evenly between the outer two
            List<int> order = Enumerable.Range(0, n).ToList();
            if (action == GaArrange.Distribute)
            {
                double sx = pts.Max(p => p.X) - pts.Min(p => p.X), sy = pts.Max(p => p.Y) - pts.Min(p => p.Y);
                order = order.OrderBy(k => sx >= sy ? pts[k].X : pts[k].Y).ToList();
            }
            double avgX = pts.Average(p => p.X), avgY = pts.Average(p => p.Y);
            for (int idx = 0; idx < n; idx++)
            {
                token.ThrowIfCancellationRequested();
                int k = order[idx]; var m = marks[k]; var p = pts[k]; G.Point to = null;
                var view = m.GetView() as D.View; double scale = view != null ? GaStyle.Scale(view, Warnings) : 50, step = stepMm * scale;
                var it = needsItem ? ItemOf(m) : null;
                if (needsItem && it == null) { noMember++; continue; }
                switch (action)
                {
                    case GaArrange.AlignRow: to = new G.Point(p.X, avgY, p.Z); break;
                    case GaArrange.AlignColumn: to = new G.Point(avgX, p.Y, p.Z); break;
                    case GaArrange.Distribute:
                        if (n < 3) throw new InvalidOperationException("Select at least 3 marks to distribute.");
                        var a = pts[order[0]]; var b = pts[order[n - 1]]; double t = idx / (double)(n - 1);
                        to = new G.Point(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t, p.Z); break;
                    case GaArrange.Horizontal: GaStyle.Turn(m, 0, Warnings); break;
                    case GaArrange.Vertical: GaStyle.Turn(m, 90, Warnings); break;
                    case GaArrange.ToMember: GaStyle.Turn(m, GaGeometry.ReadableAngle(it), Warnings); break;
                    default:
                        var d = GaGeometry.Direction(it); var nrm = new P2(-d.Y, d.X); if (nrm.Y < 0 || (Math.Abs(nrm.Y) < 1e-9 && nrm.X < 0)) nrm = new P2(-nrm.X, -nrm.Y);
                        var v2 = action == GaArrange.AlongPlus ? d : action == GaArrange.AlongMinus ? new P2(-d.X, -d.Y) : action == GaArrange.SidePlus ? nrm : new P2(-nrm.X, -nrm.Y);
                        to = new G.Point(p.X + v2.X * step, p.Y + v2.Y * step, p.Z); break;
                }
                if (to != null) GaStyle.SetInsertion(m, to);
                if (m.Modify()) result.Colored++; else result.Failed++;
            }
            if (!drawing.CommitChanges("Daywalker GA arrange marks")) throw new InvalidOperationException("Tekla could not commit the mark changes.");
            result.Drawings = 1;
            result.Messages.Insert(0, result.Colored + " of " + n + " selected marks arranged" + (noMember > 0 ? ", " + noMember + " skipped (their member is not in the last read)." : "."));
            result.Messages.AddRange(Warnings.Distinct());
            return result;
        }

        // ───────────── pre-issue check ─────────────
        public List<GaIssue> Check()
        {
            if (items.Count == 0) throw new InvalidOperationException("Press Read open drawing first.");
            lastIssues = GaCheck.Run(items, slotMarks); return lastIssues;
        }
        public int SelectDrawingObjects(IEnumerable<int> drawingIds)
        {
            Connect(); var drawing = Active(false); var ids = new HashSet<int>(drawingIds);
            var list = new ArrayList(); var e = drawing.GetSheet().GetAllObjects(typeof(D.Part));
            while (e.MoveNext()) if (e.Current is D.Part p && ids.Contains(Identity.ObjectId(p))) list.Add(p);
            if (!drawings.GetDrawingObjectSelector().SelectObjects(list, false)) throw new InvalidOperationException("Tekla could not select the parts.");
            return list.Count;
        }

        // ───────────── TOS levels ─────────────
        public RunResult AddLevels(ISet<string> keys, GaGroupBy by, GaLevelOptions o, CancellationToken token, IProgress<string> progress)
        {
            Connect(); var drawing = Active(true); var journal = ReadJournal(drawing); var result = new RunResult();
            var done = new HashSet<string>(); int n = 0;
            var candidates = ItemsOf(keys, by).Where(i => !i.Excluded && !i.HiddenNow && i.State == GaState.Visible && i.HasAxis && !string.IsNullOrWhiteSpace(i.TopLevel) && (!o.MainPartsOnly || i.IsMain))
                .GroupBy(i => i.ViewId + ":" + i.ModelId).Select(g => g.First()).OrderBy(i => i.ViewId).ThenBy(i => i.Center.Y).ThenBy(i => i.Center.X).ToList();
            foreach (var item in candidates)
            {
                token.ThrowIfCancellationRequested();
                if (!viewObjects.TryGetValue(item.ViewId, out var view)) continue;
                double scale = GaStyle.Scale(view, Warnings), length = GaGeometry.AxisLength(item);
                // lying in the view plane: projected length much larger than its depth change
                if (length < o.MinLength * scale || Math.Abs(item.AxisEndZ - item.AxisStartZ) > 0.2 * length) { result.Skipped++; continue; }
                string level = item.TopLevel.Trim(), slot = item.ViewId + ":" + level;
                if (o.OncePerLevel && done.Contains(slot)) { result.Skipped++; continue; }
                double dx = item.AxisEnd.X - item.AxisStart.X, dy = item.AxisEnd.Y - item.AxisStart.Y;
                double angle = Math.Atan2(dy, dx) * 180 / Math.PI; if (angle > 90) angle -= 180; if (angle <= -90) angle += 180;
                double nx = -dy / length, ny = dx / length; if (ny < 0) { nx = -nx; ny = -ny; }
                var c = item.Center; double off = o.Offset * scale;
                var text = GaTexts.Add(view, new G.Point(c.X + nx * off, c.Y + ny * off, 0), o.Prefix + level, o.TextHeight, angle);
                if (text == null) { result.Failed++; continue; }
                journal.CreatedTextIds.Add(Identity.ObjectId(text)); done.Add(slot); n++;
                if (n % 25 == 0) progress.Report("Levels: " + n + "...");
            }
            WriteJournal(journal);
            if (!drawing.CommitChanges("Daywalker GA levels")) throw new InvalidOperationException("Tekla could not commit the level texts.");
            result.Colored = n; result.Drawings = 1;
            result.Messages.Insert(0, n + " level texts added (" + result.Skipped + " members skipped: not lying in the view, too short, or level already shown).");
            if (candidates.Count == 0) result.Messages.Add("No visible members with a TOP_LEVEL value in the ticked rows.");
            return result;
        }

        // ───────────── mark table ─────────────
        public RunResult AddTable(GaTableOptions o, CancellationToken token)
        {
            Connect(); var drawing = Active(true); var journal = ReadJournal(drawing);
            var rows = GaTable.Rows(items, o.MainPartsOnly);
            if (rows.Count == 0) throw new InvalidOperationException("No visible assemblies to list. Read the drawing first.");
            G.Point point; D.ViewBase view;
            try { drawings.GetPicker().PickPoint("Pick the TOP LEFT corner of the mark table (Esc cancels)", out point, out view); }
            catch (D.PickerInterruptedException) { throw new OperationCanceledException("Table placement cancelled."); }
            var sheet = drawing.GetSheet(); var anchor = D.Tools.DrawingCoordinateConverter.Convert(view, sheet, point);
            var created = GaTexts.Table(sheet, anchor, o, rows);
            journal.CreatedTextIds.AddRange(created);
            WriteJournal(journal);
            if (!drawing.CommitChanges("Daywalker GA mark table")) throw new InvalidOperationException("Tekla could not commit the table.");
            var result = new RunResult { Drawings = 1, Colored = rows.Count };
            result.Messages.Add("Mark table with " + rows.Count + " assemblies (" + rows.Sum(r => r.Quantity) + " pcs, " + rows.Sum(r => r.Weight).ToString("0.#", CultureInfo.InvariantCulture) + " kg) placed.");
            return result;
        }

        /// <summary>Removes TOS texts and tables created by GA Tools (journal + ownership tag).</summary>
        private int DeleteCreatedTexts(D.Drawing drawing, GaJournal journal)
        {
            var ids = new HashSet<int>(journal.CreatedTextIds); if (ids.Count == 0) return 0;
            var list = new List<D.DrawingObject>(); var e = drawing.GetSheet().GetAllObjects();
            while (e.MoveNext())
            {
                var item = e.Current; if (!ids.Contains(Identity.ObjectId(item))) continue;
                string owner = ""; if (item.GetUserProperty("OpenDCS_Owner", ref owner) && owner == Owner) list.Add(item);
            }
            int n = 0; foreach (var item in list) if (item.Delete()) n++;
            journal.CreatedTextIds.Clear(); return n;
        }

        // ───────────── presets ─────────────
        private string PresetFolder => Path.Combine(modelPath, "OpenDCS2026", "ga-presets");
        public List<string> PresetNames()
        {
            Connect(); if (!Directory.Exists(PresetFolder)) return new List<string>();
            return Directory.GetFiles(PresetFolder, "*.json").Select(Path.GetFileNameWithoutExtension).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        }
        public void SavePreset(GaPreset preset)
        {
            Connect(); var name = string.Concat((preset.Name ?? "").Trim().Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch));
            if (name.Length == 0) throw new InvalidOperationException("Give the preset a name, e.g. Plan or Elevation.");
            preset.Name = name; JsonFiles.Write(Path.Combine(PresetFolder, name + ".json"), preset);
        }
        public GaPreset LoadPreset(string name) { Connect(); return JsonFiles.Read<GaPreset>(Path.Combine(PresetFolder, name + ".json")); }

        // ───────────── batch: drawings ticked in GA Tools, or selected in Document Manager ─────────────
        /// <summary>All GA drawings of the model (no drawing is opened).</summary>
        public List<GaDrawingInfo> ListGaDrawings()
        {
            Connect(); var list = new List<GaDrawingInfo>(); var e = drawings.GetDrawings();
            while (e.MoveNext())
                if (e.Current is D.GADrawing d) list.Add(new GaDrawingInfo { Key = Key(d), Mark = d.Mark, Name = d.Name, Locked = d.IsLocked });
            return list.GroupBy(x => x.Key).Select(g => g.First()).OrderBy(x => x.Mark, GroupOrder.Comparer(GroupMode.Assembly)).ToList();
        }

        /// <summary>Processes drawings in the background: each one is opened without showing it, changed with the
        /// current settings, saved and closed. Tekla can only edit an open drawing, so this is the closest to
        /// "without opening" the API allows.</summary>
        public RunResult RunBatch(GaPreset preset, ISet<string> keys, CancellationToken token, IProgress<string> progress)
        {
            Connect(); var result = new RunResult(); var targets = new List<D.Drawing>();
            if (keys != null && keys.Count > 0)
            {
                var e = drawings.GetDrawings();
                while (e.MoveNext()) if (e.Current != null && keys.Contains(Key(e.Current)) && targets.All(t => Key(t) != Key(e.Current))) targets.Add(e.Current);
            }
            else
            {
                var e = drawings.GetDrawingSelector().GetSelected();
                while (e.MoveNext()) if (e.Current != null) targets.Add(e.Current);
            }
            if (targets.Count == 0) throw new InvalidOperationException("Tick drawings in the list (List GA drawings), or select them in Document Manager, then press Run.");
            var original = drawings.GetActiveDrawing();
            if (original != null && !drawings.SaveActiveDrawing()) throw new InvalidOperationException("Could not save the open drawing first.");
            int index = 0;
            foreach (var target in targets)
            {
                token.ThrowIfCancellationRequested();
                string label = target.Mark + " " + target.Name; progress.Report("Drawing " + (++index) + "/" + targets.Count + ": " + label);
                if (target.IsLocked) { result.Failed++; result.Messages.Add(label + ": locked, skipped."); continue; }
                try
                {
                    Open(target, false); drawingKey = null;
                    Read(preset.SelectedViewsOnly, preset.AssembliesOnly, new GaClassifyOptions { BehindCoverage = preset.BehindCoveragePercent / 100.0 }, token, progress);
                    var all = new HashSet<string>(items.Select(i => i.Key(GaGroupBy.Profile)), StringComparer.OrdinalIgnoreCase);
                    var parts = new List<string>();
                    if (preset.RunCleanup) parts.Add(ApplyVisibility(all, GaGroupBy.Profile, preset.Visibility, token, progress).Messages.FirstOrDefault());
                    if (preset.RunMarks) parts.Add(CreateMarks(all, GaGroupBy.Profile, preset.Marks, token, progress).Messages.FirstOrDefault());
                    if (preset.RunRestyle) parts.Add(RestyleMarks(all, GaGroupBy.Profile, preset.Marks, true, token, progress).Messages.FirstOrDefault());
                    if (preset.RunLevels) parts.Add(AddLevels(all, GaGroupBy.Profile, preset.Levels, token, progress).Messages.FirstOrDefault());
                    if (!drawings.SaveActiveDrawing()) throw new InvalidOperationException("save failed");
                    result.Drawings++; result.Messages.Add(label + ": " + string.Join(" | ", parts.Where(p => !string.IsNullOrEmpty(p))));
                }
                catch (OperationCanceledException) { throw; }
                catch (Exception ex) { result.Failed++; result.Messages.Add(label + ": " + ex.Message); }
                finally { var active = drawings.GetActiveDrawing(); if (active != null) drawings.CloseActiveDrawing(true); }
            }
            if (original != null) { try { Open(original, true); } catch (Exception) { result.Messages.Add("Could not reopen the drawing that was open before."); } }
            items = new List<GaItem>(); drawingKey = null;
            result.Messages.Insert(0, result.Drawings + " of " + targets.Count + " drawings processed and saved, " + result.Failed + " failed.");
            return result;
        }
        private void Open(D.Drawing target, bool show)
        {
            var current = drawings.GetActiveDrawing();
            if (current != null) { drawings.SaveActiveDrawing(); drawings.CloseActiveDrawing(true); }
            if (!drawings.SetActiveDrawing(target, show)) throw new InvalidOperationException("Tekla could not open " + target.Mark);
            for (int i = 0; i < 30; i++) { var a = drawings.GetActiveDrawing(); if (a != null && Key(a) == Key(target)) return; Thread.Sleep(100); }
            throw new InvalidOperationException("Tekla did not open " + target.Mark + " (drawing may need updating).");
        }
    }

    /// <summary>
    /// Mark look and measuring through reflection on the live Tekla objects, so the program adapts to the
    /// installed Tekla version and names exactly what is missing if a property does not exist.
    /// </summary>
    internal static class GaStyle
    {
        public static void Note(List<string> warnings, string text) { if (warnings != null && !warnings.Contains(text)) warnings.Add(text); }

        /// <summary>Public instance property by name. When a Tekla class re-declares a property of its base
        /// (e.g. Mark.Attributes over MarkBase.Attributes) the most derived one wins instead of failing as ambiguous.</summary>
        private static PropertyInfo Prop(object o, string name)
        {
            for (var t = o.GetType(); t != null; t = t.BaseType)
            {
                var p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly);
                if (p != null) return p;
            }
            return null;
        }
        private static object Get(object o, string name)
        {
            var p = Prop(o, name);
            if (p == null) throw new MissingMemberException(o.GetType().Name + "." + name + " is not available in this Tekla version.");
            return p.GetValue(o, null);
        }
        private static void Set(object o, string name, object value)
        {
            var p = Prop(o, name);
            for (var t = o.GetType(); (p == null || !p.CanWrite) && t != null; t = t.BaseType)
                p = t.GetProperty(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly) is PropertyInfo q && q.CanWrite ? q : p;
            if (p == null || !p.CanWrite) throw new MissingMemberException(o.GetType().Name + "." + name + " cannot be set in this Tekla version.");
            p.SetValue(o, value, null);
        }

        /// <summary>View scale (e.g. 100 for 1:100); falls back to 50 with a note.</summary>
        public static double Scale(D.View view, List<string> warnings)
        {
            try { var s = Convert.ToDouble(Get(Get(view, "Attributes"), "Scale"), CultureInfo.InvariantCulture); if (s > 0) return s; }
            catch (Exception) { }
            Note(warnings, "View scale unavailable; offsets assume 1:50."); return 50;
        }

        public static G.Point Insertion(D.Mark mark) => (G.Point)Get(mark, "InsertionPoint");
        public static void SetInsertion(D.Mark mark, G.Point p) => Set(mark, "InsertionPoint", p);

        /// <summary>Turns the mark text to an angle (degrees) via the mark attributes, whatever Tekla names it.</summary>
        public static void Turn(D.Mark mark, double angle, List<string> warnings)
        {
            try
            {
                var attrs = Get(mark, "Attributes");
                var p = Prop(attrs, "RotationAngle") ?? Prop(attrs, "Angle");
                if (p == null || !p.CanWrite) { Note(warnings, "Mark rotation is not available in this Tekla version; marks on the part stay horizontal."); return; }
                p.SetValue(attrs, Convert.ChangeType(angle, p.PropertyType, CultureInfo.InvariantCulture), null);
                Set(mark, "Attributes", attrs);
            }
            catch (Exception ex) { Note(warnings, "Mark rotation could not be set (" + (ex.InnerException ?? ex).Message + "); marks on the part stay horizontal."); }
        }

        /// <summary>Text height, font, colors, bold and frame. Values left at "(keep)" / 0 keep the properties file.
        /// Returns true when something was set.</summary>
        public static bool Apply(D.Mark mark, GaMarkStyle style, List<string> warnings)
        {
            if (style == null || !style.Enabled) return false;
            bool changed = false;
            try
            {
                var attrs = Get(mark, "Attributes");
                if (!string.IsNullOrWhiteSpace(style.FrameType) || !string.IsNullOrWhiteSpace(style.FrameColor))
                {
                    var type = default(D.FrameTypes); try { type = (D.FrameTypes)Enum.Parse(typeof(D.FrameTypes), "Rectangular"); } catch (ArgumentException) { } D.DrawingColors frameColor = D.DrawingColors.Black;
                    try { var old = Get(attrs, "Frame"); type = (D.FrameTypes)Get(old, "Type"); frameColor = (D.DrawingColors)Get(old, "Color"); } catch (Exception) { }
                    if (!string.IsNullOrWhiteSpace(style.FrameType)) type = (D.FrameTypes)Enum.Parse(typeof(D.FrameTypes), style.FrameType);
                    frameColor = Color(style.FrameColor, frameColor);
                    Set(attrs, "Frame", new D.Frame(type, frameColor)); changed = true;
                }
                if (style.TextHeight > 0 || !string.IsNullOrWhiteSpace(style.TextColor) || style.Bold || !string.IsNullOrWhiteSpace(style.Font))
                {
                    int fonts = 0;
                    if (Get(attrs, "Content") is IEnumerable content) fonts = SetFonts(content, style);
                    if (fonts == 0) Note(warnings, "The mark has no text elements to resize (empty properties file?).");
                    changed |= fonts > 0;
                }
                if (changed) Set(mark, "Attributes", attrs);
            }
            catch (Exception ex) { Note(warnings, "Mark style could not be fully applied: " + (ex.InnerException ?? ex).Message); }
            return changed;
        }
        /// <summary>Sets the font on every text / property element, also inside nested containers.</summary>
        private static int SetFonts(IEnumerable content, GaMarkStyle style)
        {
            int n = 0;
            foreach (var element in content)
            {
                if (element == null) continue;
                var fp = Prop(element, "Font");
                if (fp != null && fp.CanWrite)
                {
                    var old = fp.GetValue(element, null);
                    double height = style.TextHeight > 0 ? style.TextHeight : old != null ? Convert.ToDouble(Get(old, "Height"), CultureInfo.InvariantCulture) : 3.5;
                    string font = !string.IsNullOrWhiteSpace(style.Font) ? style.Font : old != null ? (string)Get(old, "Name") : "Arial";
                    D.DrawingColors color = D.DrawingColors.Black; try { if (old != null) color = (D.DrawingColors)Get(old, "Color"); } catch (Exception) { }
                    bool italic = false; try { if (old != null) italic = (bool)Get(old, "Italic"); } catch (Exception) { }
                    color = Color(style.TextColor, color);
                    fp.SetValue(element, new D.FontAttributes(new D.TeklaDrawingColor(color), height, font, italic, style.Bold), null); n++;
                }
                else if (element is IEnumerable nested && !(element is string)) n += SetFonts(nested, style);
            }
            return n;
        }

        /// <summary>Replaces the mark text: assembly position and/or the profile of the marked part
        /// (the main part when marking per assembly). Built from Tekla's own part-mark elements, found at runtime.</summary>
        public static bool Content(D.Mark mark, GaMarkContent kind, GaMarkStyle style, List<string> warnings)
        {
            if (kind == GaMarkContent.File) return false;
            try
            {
                var asm = typeof(D.Mark).Assembly;
                var types = asm.GetTypes().FirstOrDefault(t => t.Name == "PartMarkPropertyElementTypes")
                    ?? throw new MissingMemberException("PartMarkPropertyElementTypes");
                var propertyType = asm.GetTypes().First(t => t.Name == "PropertyElement");
                var textType = asm.GetTypes().First(t => t.Name == "TextElement");
                var newLineType = asm.GetTypes().FirstOrDefault(t => t.Name == "NewLineElement");
                object Element(string name) => Activator.CreateInstance(propertyType, types.GetMethod(name, BindingFlags.Public | BindingFlags.Static).Invoke(null, null));
                var attrs = Get(mark, "Attributes"); var content = Get(attrs, "Content");
                var add = content.GetType().GetMethod("Add"); var clear = content.GetType().GetMethod("Clear");
                if (add == null || clear == null) throw new MissingMemberException("ContainerElement.Add / Clear");
                clear.Invoke(content, null);
                add.Invoke(content, new[] { Element("AssemblyPosition") });
                // Tekla drops a text element that is only a space, so the profile goes in brackets: 14 (L180*100*6).
                if (kind == GaMarkContent.AssemblyAndProfile) { add.Invoke(content, new[] { Activator.CreateInstance(textType, " (") }); add.Invoke(content, new[] { Element("Profile") }); add.Invoke(content, new[] { Activator.CreateInstance(textType, ")") }); }
                else if (kind == GaMarkContent.AssemblyOverProfile)
                {
                    add.Invoke(content, new[] { newLineType != null ? Activator.CreateInstance(newLineType) : Activator.CreateInstance(textType, " ") });
                    add.Invoke(content, new[] { Element("Profile") });
                }
                try { Set(attrs, "Content", content); } catch (MissingMemberException) { /* edited in place */ }
                Set(mark, "Attributes", attrs);
                return true;
            }
            catch (Exception ex) { Note(warnings, "Mark text could not be set (" + (ex.InnerException ?? ex).Message + "); the properties file text was kept."); return false; }
        }
        private static D.DrawingColors Color(string name, D.DrawingColors fallback) =>
            string.IsNullOrWhiteSpace(name) ? fallback : (D.DrawingColors)Enum.Parse(typeof(D.DrawingColors), name);

        /// <summary>Axis-aligned box of a mark in view coordinates.</summary>
        public static bool Bounds(D.DrawingObject mark, out Box2 box)
        {
            box = default(Box2);
            try
            {
                var method = mark.GetType().GetMethod("GetAxisAlignedBoundingBox", Type.EmptyTypes);
                if (!(method?.Invoke(mark, null) is D.RectangleBoundingBox b) || b.Width <= 0 || b.Height <= 0) return false;
                var ul = b.UpperLeft; box = new Box2(ul.X, ul.Y - b.Height, ul.X + b.Width, ul.Y); return true;
            }
            catch (Exception) { return false; }
        }

        /// <summary>Shifts a placed mark. Along its axis it stays a base-line mark; sideways it gets a leader to the part.</summary>
        public static bool Move(D.Mark mark, GaItem item, P2 move, P2 axis, List<string> warnings)
        {
            try
            {
                var p = (G.Point)Get(mark, "InsertionPoint");
                double l = Math.Sqrt(axis.X * axis.X + axis.Y * axis.Y), along = l < 1e-9 ? 1 : Math.Abs(move.X * axis.X + move.Y * axis.Y) / (l * Math.Sqrt(move.X * move.X + move.Y * move.Y));
                if (along < 0.99) { var c = item.Center; Set(mark, "Placing", new D.LeaderLinePlacing(new G.Point(c.X, c.Y, 0))); }
                Set(mark, "InsertionPoint", new G.Point(p.X + move.X, p.Y + move.Y, p.Z));
                return mark.Modify();
            }
            catch (Exception ex) { Note(warnings, "A mark could not be moved: " + (ex.InnerException ?? ex).Message); return false; }
        }
    }

    /// <summary>TOS texts and the mark table: plain Tekla texts/rectangles tagged as GA Tools objects.</summary>
    internal static class GaTexts
    {
        public static D.Text Add(D.ViewBase view, G.Point at, string content, double height, double angle)
        {
            var font = new D.FontAttributes(new D.TeklaDrawingColor(D.DrawingColors.Black), height, "Arial", false, false);
            var attributes = new D.Text.TextAttributes()
            {
                Font = font, Alignment = D.TextAlignment.Left, Angle = angle,
                Frame = new D.Frame(D.FrameTypes.None, D.DrawingColors.Black),
                PreferredPlacing = D.PreferredTextPlacingTypes.PointPlacingType(),
                PlacingAttributes = new D.PlacingAttributes { IsFixed = true },
                TransparentBackground = true, CustomPresentation = ""
            };
            var text = new D.Text(view, at, content, new D.PointPlacing(), attributes);
            if (!text.Insert()) return null;
            text.SetUserProperty("OpenDCS_Owner", "DW_GA_TOOLS");
            return text;
        }

        /// <summary>Simple bordered table on the sheet (paper mm). Returns created object ids.</summary>
        public static List<int> Table(D.ViewBase sheet, G.Point topLeft, GaTableOptions o, List<GaTableRow> rows)
        {
            var ids = new List<int>(); double h = o.TextHeight, rowH = h * 2.0, pad = h * 0.5;
            string[] head = { "MARK", "PROFILE", "QTY", "WEIGHT (kg)" };
            var cells = rows.Select(r => new[] { r.Mark, r.Profile, r.Quantity.ToString(CultureInfo.InvariantCulture), r.Weight.ToString("0.#", CultureInfo.InvariantCulture) }).ToList();
            var widths = Enumerable.Range(0, 4).Select(c => Math.Max(head[c].Length, cells.Count == 0 ? 0 : cells.Max(r => (r[c] ?? "").Length)) * h * 0.75 + 2 * pad).ToArray();
            double total = widths.Sum(), y = topLeft.Y;
            void Box(double x0, double y0, double x1, double y1)
            {
                var a = new D.Rectangle.RectangleAttributes(); a.Hatch.Name = ""; a.Hatch.DrawBackgroundColor = false; a.BehindModelObjects = false;
                var r = new D.Rectangle(sheet, new G.Point(x0, y0), new G.Point(x1, y1), a);
                if (r.Insert()) { r.SetUserProperty("OpenDCS_Owner", "DW_GA_TOOLS"); ids.Add(Identity.ObjectId(r)); }
            }
            void Row(string[] values, double top)
            {
                double x = topLeft.X;
                for (int c = 0; c < 4; c++)
                {
                    Box(x, top - rowH, x + widths[c], top);
                    var t = Add(sheet, new G.Point(x + pad, top - rowH + pad, 0), values[c] ?? "", h, 0); if (t != null) ids.Add(Identity.ObjectId(t));
                    x += widths[c];
                }
            }
            var title = Add(sheet, new G.Point(topLeft.X, y + pad, 0), o.Title, h * 1.2, 0); if (title != null) ids.Add(Identity.ObjectId(title));
            Row(head, y); y -= rowH;
            foreach (var r in cells) { Row(r, y); y -= rowH; }
            var totals = Add(sheet, new G.Point(topLeft.X + pad, y - rowH + pad, 0), "TOTAL  " + rows.Sum(r => r.Quantity) + " pcs   " + rows.Sum(r => r.Weight).ToString("0.#", CultureInfo.InvariantCulture) + " kg", h, 0);
            if (totals != null) ids.Add(Identity.ObjectId(totals));
            return ids;
        }
    }
}
