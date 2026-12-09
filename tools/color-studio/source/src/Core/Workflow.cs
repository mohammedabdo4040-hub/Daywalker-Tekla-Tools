using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace OpenDcs.Core
{
    // Per-model, per-grouping styles: absent groups are retained for future scans.
    public sealed class ProjectColors
    {
        public int Version = 1;
        public Dictionary<string, List<ColorGroup>> Schemes = new Dictionary<string, List<ColorGroup>>(StringComparer.OrdinalIgnoreCase);
        public void Remember(string identity, IEnumerable<ColorGroup> rows)
        {
            Validate();
            var map = Schemes.TryGetValue(identity, out var saved)
                ? saved.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, ColorGroup>(StringComparer.OrdinalIgnoreCase);
            foreach (var row in rows) { var copy = row.Copy(); copy.Count = 0; copy.Weight = 0; map[row.Key] = copy; }
            Schemes[identity] = map.Values.ToList();
        }
        public void Restore(string identity, IList<ColorGroup> rows)
        {
            Validate();
            if (!Schemes.TryGetValue(identity, out var saved)) return;
            var map = saved.ToDictionary(g => g.Key, StringComparer.OrdinalIgnoreCase);
            var used = saved.Select(g => g.Line.Hex).ToList();
            foreach (var row in rows)
            {
                if (map.TryGetValue(row.Key, out var previous)) { row.CopyStyle(previous); continue; }
                // Only NEW groups are assigned alternatives. Existing colors never move.
                var best = row.Line.Hex;
                double distance = used.Count == 0 ? double.MaxValue : used.Min(c => Palette.Distance(best, c));
                if (distance < 22)
                    for (int i = 0; i < 180; i++)
                    {
                        var candidate = OkLch.Strong(i * 137.507764 % 360, .48 + (i % 3) * .06);
                        var score = used.Min(c => Palette.Distance(candidate, c));
                        if (score > distance) { distance = score; best = candidate; }
                    }
                row.Line = new ColorSpec { Hex = best }; row.Face = row.Line.Copy(); used.Add(best);
            }
        }
        public void Validate()
        {
            if (Version != 1 || Schemes == null) throw new InvalidDataException("Invalid project colors file.");
            foreach (var list in Schemes.Values)
            {
                if (list == null || list.Any(g => g == null || string.IsNullOrWhiteSpace(g.Key) || g.Line == null || g.Face == null)
                    || list.GroupBy(g => g.Key, StringComparer.OrdinalIgnoreCase).Any(g => g.Count() > 1))
                    throw new InvalidDataException("Invalid project color groups.");
                foreach (var g in list) { g.Line.Validate(); g.Face.Validate(); }
            }
        }
    }
    public static class WorkflowTemplates
    {
        public static Options Create(int index, Options current)
        {
            if (index < 0 || index > 2) throw new ArgumentOutOfRangeException(nameof(index));
            var result = current.Copy();
            result.Mode = index == 0 ? GroupMode.Profile : index == 1 ? GroupMode.Phase : GroupMode.Material;
            result.Uda = ""; result.Visible = true; result.Hidden = true; result.Section = true;
            result.SectionFace = true; result.AddLegend = true; result.LegendInfo = LegendInfo.LabelAndCount;
            result.LegendSize = LegendSize.Medium; result.FillMode = FillMode.WhiteTint;
            return result;
        }
        public static void Style(IList<ColorGroup> rows, int index)
        {
            PrintPalette.Assign(rows, rows, false);
            foreach (var row in rows) { row.Face = row.Line.Copy(); row.FaceEnabled = index != 0; row.LineEnabled = true; row.Opacity = 50; row.Skip = false; row.SkipLegend = false; }
        }
    }
    public static class FillSettings
    {
        // Approximate density, not calibrated alpha coverage. 100% switches to SOLID.
        public static double HatchScale(double opacity)
        {
            if (double.IsNaN(opacity) || double.IsInfinity(opacity) || opacity <= 0 || opacity >= 100)
                throw new ArgumentOutOfRangeException(nameof(opacity));
            return Math.Max(.15, Math.Min(10, 50.0 / opacity));
        }
    }
    public static class UndoPolicy
    {
        // Retrying a partial undo accepts already-restored objects; external edits are a conflict.
        public static bool CanRestore(bool complete, string original, string applied, string current)
        { return !complete || applied == null || current == applied || current == original; }
    }
    public sealed class CapturedSelection
    {
        public string ModelPath { get; set; }
        public List<string> Keys { get; set; } = new List<string>();
        public void Validate(string modelPath)
        {
            if (!string.Equals(ModelPath, modelPath, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Captured drawings belong to another model. Capture the selection again.");
            if (Keys == null || Keys.Count == 0 || Keys.Any(string.IsNullOrWhiteSpace) || Keys.Distinct(StringComparer.Ordinal).Count() != Keys.Count)
                throw new InvalidOperationException("No valid captured drawings. Select drawing rows in Document Manager, then click Capture selected drawings.");
        }
        public List<string> MatchingKeys(IEnumerable<string> available, IEnumerable<string> matchingType)
        {
            Validate(ModelPath);
            var live = new HashSet<string>(available, StringComparer.Ordinal);
            var missing = Keys.Where(k=>!live.Contains(k)).ToList();
            if (missing.Count > 0) throw new InvalidOperationException(missing.Count + " captured drawing(s) no longer exist. Capture the selection again.");
            var allowed = new HashSet<string>(matchingType, StringComparer.Ordinal);
            var result = Keys.Where(allowed.Contains).ToList();
            if (result.Count == 0) throw new InvalidOperationException("The drawing type filter excludes every captured drawing. Choose All or change the filter.");
            return result;
        }
    }
    public sealed class SelectionSummary
    {
        public int Count;
        public List<string> Marks = new List<string>();
        public override string ToString() => Count + " captured drawing(s): " + string.Join(", ", Marks.Take(4)) + (Count > 4 ? " …" : "");
    }
    public sealed class DrawingTarget
    {
        public string Key, Mark, Name, Error;
        public bool Locked;
        public int? Objects;
        public override string ToString() => Mark + " | " + Name + " | " + (Locked ? "LOCKED" : Error != null ? Error : (Objects?.ToString() ?? "?") + " drawing parts");
    }
    public sealed class BatchPlan
    {
        public string ModelPath;
        public Options Options;
        public List<DrawingTarget> Targets = new List<DrawingTarget>();
        public override string ToString() => Targets.Count + " drawing(s), " + Targets.Count(t => t.Locked) + " locked, "
            + Targets.Where(t => !t.Locked && t.Error == null).Sum(t => t.Objects ?? 0) + " counted drawing parts; " + Targets.Count(t=>!t.Locked && !t.Objects.HasValue) + " drawing count(s) pending. Views can repeat parts.";
    }
}
