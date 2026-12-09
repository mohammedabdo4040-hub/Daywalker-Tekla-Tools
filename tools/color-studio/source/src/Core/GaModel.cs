using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenDcs.Core
{
    /// <summary>How a part sits in one drawing view.</summary>
    public enum GaState
    {
        /// <summary>Seen from the front: candidate for a mark.</summary>
        Visible,
        /// <summary>Fully covered by parts that are entirely in front of it.</summary>
        Behind,
        /// <summary>Crosses the front or back limit of the view depth (e.g. a column cut by a plan view).</summary>
        Cut,
        /// <summary>Completely outside the view box.</summary>
        Outside,
        /// <summary>Geometry could not be read.</summary>
        Unknown
    }

    public enum GaGroupBy { Profile, Name, Assembly, PartPosition, Class, Material }

    /// <summary>One drawing-part instance (a model part as it appears in one view).</summary>
    public sealed class GaItem
    {
        public int DrawingId, ModelId, ViewId;
        /// <summary>Model id of the assembly this part belongs to (0 = none / unknown).</summary>
        public int AssemblyId;
        public string ViewLabel, Profile, Name, Class, Material, Assembly, PartPosition;
        public bool IsMain, Excluded, HiddenNow, HasMark;
        public GaState State = GaState.Unknown;
        /// <summary>Box in view display coordinates (mm). Z points toward the viewer.</summary>
        public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ;
        public bool HasGeometry;
        /// <summary>2D silhouette (convex hull of solid vertices) in view coordinates.</summary>
        public List<P2> Hull = new List<P2>();
        /// <summary>Part axis projected to the view (center line start/end).</summary>
        public P2 AxisStart, AxisEnd;
        public bool HasAxis;
        /// <summary>Depth (view Z) of the axis ends: equal for a member lying in the view plane.</summary>
        public double AxisStartZ, AxisEndZ;
        /// <summary>Report TOP_LEVEL as Tekla formats it (e.g. "+6000" or "+6.000"), and assembly weight in kg.</summary>
        public string TopLevel; public double AssemblyWeight;
        public double Coverage;

        public string Key(GaGroupBy by)
        {
            string v;
            switch (by)
            {
                case GaGroupBy.Name: v = Name; break;
                case GaGroupBy.Assembly: v = Assembly; break;
                case GaGroupBy.PartPosition: v = PartPosition; break;
                case GaGroupBy.Class: v = Class; break;
                case GaGroupBy.Material: v = Material; break;
                default: v = Profile; break;
            }
            return string.IsNullOrWhiteSpace(v) ? "(not set)" : v.Trim();
        }
        public PartFacts Facts => new PartFacts { Profile = Profile, Name = Name, Class = Class, Material = Material, Assembly = Assembly };
        public P2 Center => HasAxis ? new P2((AxisStart.X + AxisEnd.X) / 2, (AxisStart.Y + AxisEnd.Y) / 2) : new P2((MinX + MaxX) / 2, (MinY + MaxY) / 2);
    }

    public struct P2
    {
        public double X, Y;
        public P2(double x, double y) { X = x; Y = y; }
        public override string ToString() => X.ToString("0.#") + "," + Y.ToString("0.#");
    }

    /// <summary>View depth/extent limits in the same coordinates as the items.</summary>
    public sealed class ViewBox { public double MinX, MinY, MinZ, MaxX, MaxY, MaxZ; }

    public sealed class GaClassifyOptions
    {
        /// <summary>Part counts as Behind when at least this share of it (0-1) is covered by parts fully in front.</summary>
        public double BehindCoverage = 0.92;
        /// <summary>Tolerance in mm for "in front" and "crosses the depth limit" tests.</summary>
        public double Tolerance = 2.0;
    }

    /// <summary>Pure geometry: decides Visible / Behind / Cut / Outside for the parts of one view.</summary>
    public static class GaGeometry
    {
        public static void Classify(IList<GaItem> viewItems, ViewBox box, GaClassifyOptions options)
        {
            options = options ?? new GaClassifyOptions();
            double tol = options.Tolerance;
            var solid = viewItems.Where(i => i.HasGeometry).ToList();
            foreach (var item in viewItems)
            {
                item.Coverage = 0;
                if (!item.HasGeometry) { item.State = GaState.Unknown; continue; }
                if (box != null)
                {
                    bool outside = item.MaxX < box.MinX - tol || item.MinX > box.MaxX + tol || item.MaxY < box.MinY - tol || item.MinY > box.MaxY + tol
                        || item.MaxZ < box.MinZ - tol || item.MinZ > box.MaxZ + tol;
                    if (outside) { item.State = GaState.Outside; continue; }
                    // "Cut" = the member runs THROUGH the view depth (a purlin or brace pointing at the viewer,
                    // a column in a plan). A member lying in the view plane that is merely wider than the view
                    // depth (column or rafter on the grid line) is NOT cut: judge by its axis, not its box.
                    double zLo = item.HasAxis ? Math.Min(item.AxisStartZ, item.AxisEndZ) : item.MinZ;
                    double zHi = item.HasAxis ? Math.Max(item.AxisStartZ, item.AxisEndZ) : item.MaxZ;
                    if (item.HasAxis && (zHi < box.MinZ - tol || zLo > box.MaxZ + tol)) { item.State = GaState.Outside; continue; }
                    bool crossesBack = zLo < box.MinZ - tol && zHi > box.MinZ + tol;
                    bool crossesFront = zHi > box.MaxZ + tol && zLo < box.MaxZ - tol;
                    bool alongDepth = !item.HasAxis || Math.Abs(item.AxisEndZ - item.AxisStartZ) > 0.3 * Math.Max(AxisLength(item), 1e-6);
                    if ((crossesBack || crossesFront) && alongDepth) { item.State = GaState.Cut; continue; }
                }
                item.State = GaState.Visible;
            }
            // Occlusion: only parts that are entirely nearer the viewer can hide another part.
            foreach (var item in solid)
            {
                if (item.State != GaState.Visible) continue;
                // Parts already hidden in the drawing do not cover anything.
                var front = solid.Where(q => !ReferenceEquals(q, item) && q.State != GaState.Outside && !q.HiddenNow
                    && q.MinZ >= item.MaxZ - tol
                    && q.MaxX >= item.MinX && q.MinX <= item.MaxX && q.MaxY >= item.MinY && q.MinY <= item.MaxY).ToList();
                if (front.Count == 0) continue;
                var samples = Samples(item);
                if (samples.Count == 0) continue;
                int covered = samples.Count(p => front.Any(q => Inside(q, p)));
                item.Coverage = covered / (double)samples.Count;
                if (item.Coverage >= options.BehindCoverage) item.State = GaState.Behind;
            }
        }

        /// <summary>Points spread over the part's silhouette plus its axis.</summary>
        public static List<P2> Samples(GaItem item)
        {
            var result = new List<P2>();
            var hull = item.Hull != null && item.Hull.Count >= 3 ? item.Hull : Rect(item);
            const int n = 9;
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    var p = new P2(item.MinX + (item.MaxX - item.MinX) * (i + .5) / n, item.MinY + (item.MaxY - item.MinY) * (j + .5) / n);
                    if (InsideConvex(hull, p)) result.Add(p);
                }
            if (item.HasAxis)
                for (int k = 1; k < 10; k++)
                {
                    double t = k / 10.0;
                    result.Add(new P2(item.AxisStart.X + (item.AxisEnd.X - item.AxisStart.X) * t, item.AxisStart.Y + (item.AxisEnd.Y - item.AxisStart.Y) * t));
                }
            if (result.Count == 0) result.Add(item.Center);
            return result;
        }

        private static bool Inside(GaItem q, P2 p)
        {
            if (p.X < q.MinX - 1e-6 || p.X > q.MaxX + 1e-6 || p.Y < q.MinY - 1e-6 || p.Y > q.MaxY + 1e-6) return false;
            return InsideConvex(q.Hull != null && q.Hull.Count >= 3 ? q.Hull : Rect(q), p);
        }

        /// <summary>Outline of a member from its axis and box when the exact solid outline is not available:
        /// a strip along the axis as wide as the member, instead of the (huge) bounding box of a sloped member.</summary>
        public static List<P2> Band(GaItem i)
        {
            if (!i.HasAxis) return Rect(i);
            double dx = i.AxisEnd.X - i.AxisStart.X, dy = i.AxisEnd.Y - i.AxisStart.Y, l = Math.Sqrt(dx * dx + dy * dy);
            if (l < 1e-6) return Rect(i);
            double ux = dx / l, uy = dy / l, nx = -uy, ny = ux;
            // box size = axis extent + width projected on each axis -> estimate the width
            double w = Math.Max(Math.Max(i.MaxX - i.MinX - Math.Abs(dx), i.MaxY - i.MinY - Math.Abs(dy)), 1);
            double h = w / 2;
            var a = new P2(i.AxisStart.X - ux * h, i.AxisStart.Y - uy * h); var b = new P2(i.AxisEnd.X + ux * h, i.AxisEnd.Y + uy * h);
            return ConvexHull(new[] { new P2(a.X + nx * h, a.Y + ny * h), new P2(a.X - nx * h, a.Y - ny * h), new P2(b.X + nx * h, b.Y + ny * h), new P2(b.X - nx * h, b.Y - ny * h) });
        }

        public static List<P2> Rect(GaItem i) => new List<P2> { new P2(i.MinX, i.MinY), new P2(i.MaxX, i.MinY), new P2(i.MaxX, i.MaxY), new P2(i.MinX, i.MaxY) };

        /// <summary>Counter-clockwise convex hull (Andrew's monotone chain).</summary>
        public static List<P2> ConvexHull(IEnumerable<P2> input)
        {
            var pts = input.Distinct(new P2Comparer()).OrderBy(p => p.X).ThenBy(p => p.Y).ToList();
            if (pts.Count < 3) return pts;
            var hull = new List<P2>();
            foreach (var p in pts) { while (hull.Count >= 2 && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            int lower = hull.Count + 1;
            for (int i = pts.Count - 2; i >= 0; i--) { var p = pts[i]; while (hull.Count >= lower && Cross(hull[hull.Count - 2], hull[hull.Count - 1], p) <= 0) hull.RemoveAt(hull.Count - 1); hull.Add(p); }
            hull.RemoveAt(hull.Count - 1);
            return hull;
        }

        public static bool InsideConvex(IList<P2> ccw, P2 p)
        {
            if (ccw.Count < 3) return false;
            for (int i = 0; i < ccw.Count; i++)
                if (Cross(ccw[i], ccw[(i + 1) % ccw.Count], p) < -1e-6) return false;
            return true;
        }
        private static double Cross(P2 o, P2 a, P2 b) => (a.X - o.X) * (b.Y - o.Y) - (a.Y - o.Y) * (b.X - o.X);
        private sealed class P2Comparer : IEqualityComparer<P2>
        {
            public bool Equals(P2 a, P2 b) => Math.Abs(a.X - b.X) < 1e-6 && Math.Abs(a.Y - b.Y) < 1e-6;
            public int GetHashCode(P2 p) => (Math.Round(p.X, 3).GetHashCode() * 397) ^ Math.Round(p.Y, 3).GetHashCode();
        }

        /// <summary>Axis angle in degrees, folded to -90..90 so text along the member reads left-to-right / bottom-up.</summary>
        public static double ReadableAngle(GaItem i)
        {
            if (!i.HasAxis) return 0;
            double a = Math.Atan2(i.AxisEnd.Y - i.AxisStart.Y, i.AxisEnd.X - i.AxisStart.X) * 180 / Math.PI;
            if (a > 90) a -= 180; if (a <= -90) a += 180;
            return Math.Round(a, 2);
        }

        /// <summary>Unit direction of the member axis, from its lower / left end (1,0 without an axis).</summary>
        public static P2 Direction(GaItem i)
        {
            if (!i.HasAxis) return new P2(1, 0);
            P2 a = i.AxisStart, b = i.AxisEnd;
            if (a.Y > b.Y + 1e-6 || (Math.Abs(a.Y - b.Y) <= 1e-6 && a.X > b.X)) { var tmp = a; a = b; b = tmp; }
            double dx = b.X - a.X, dy = b.Y - a.Y, l = Math.Sqrt(dx * dx + dy * dy);
            return l < 1e-9 ? new P2(1, 0) : new P2(dx / l, dy / l);
        }

        /// <summary>Point on the member axis at t (0 = start, 1 = end); the box middle when there is no axis.</summary>
        public static P2 PointAt(GaItem i, double t)
        {
            if (!i.HasAxis) return i.Center;
            t = Math.Max(0, Math.Min(1, t));
            // measure from the lower / left end so "start" means the same thing on every member
            P2 a = i.AxisStart, b = i.AxisEnd;
            if (a.Y > b.Y + 1e-6 || (Math.Abs(a.Y - b.Y) <= 1e-6 && a.X > b.X)) { var tmp = a; a = b; b = tmp; }
            return new P2(a.X + (b.X - a.X) * t, a.Y + (b.Y - a.Y) * t);
        }

        /// <summary>Per-mark position along the member and side (+1/-1) after staggering neighbours:
        /// members with the same direction are ordered across their axis and alternate 0.5 -> 0.3/0.7, side +/-.</summary>
        public static Dictionary<GaItem, (double t, int side)> Stagger(IList<GaItem> items, double along, int side, bool stagger)
        {
            var result = new Dictionary<GaItem, (double, int)>();
            foreach (var i in items) result[i] = (along, side);
            if (!stagger) return result;
            foreach (var g in items.GroupBy(i => (int)Math.Round(ReadableAngle(i) / 10.0)))
            {
                double ang = (g.Key * 10.0) * Math.PI / 180, nx = -Math.Sin(ang), ny = Math.Cos(ang);
                int k = 0;
                foreach (var i in g.OrderBy(i => i.Center.X * nx + i.Center.Y * ny).ThenBy(i => i.Center.X * Math.Cos(ang) + i.Center.Y * Math.Sin(ang)))
                {
                    bool odd = (k++ % 2) == 1;
                    double t = Math.Max(0.15, Math.Min(0.85, along + (odd ? 0.2 : -0.2) * (along >= 0.5 ? 1 : -1)));
                    result[i] = (odd ? t : along, side == 0 ? 0 : (odd ? -side : side));
                }
            }
            return result;
        }

        /// <summary>Length of the projected axis in view units.</summary>
        public static double AxisLength(GaItem i) => i.HasAxis ? Math.Sqrt(Math.Pow(i.AxisEnd.X - i.AxisStart.X, 2) + Math.Pow(i.AxisEnd.Y - i.AxisStart.Y, 2)) : 0;
    }

    /// <summary>One table row in GA Tools: a group of drawing-part instances.</summary>
    public sealed class GaGroup : Observable
    {
        private bool include = true;
        public string Key { get; set; }
        public bool Include { get => include; set => Set(ref include, value); }
        /// <summary>Profiles and names of the parts in this group (the main part's in assembly mode).</summary>
        public string Profiles { get; set; }
        public string Names { get; set; }
        public int Instances { get; set; }
        public int Visible { get; set; }
        public int Behind { get; set; }
        public int Cut { get; set; }
        public int Outside { get; set; }
        public int Hidden { get; set; }
        public int Marked { get; set; }
        public int Main { get; set; }
        public bool Excluded { get; set; }
        public string Note => Excluded ? "Excluded" : Hidden == Instances && Instances > 0 ? "All hidden" : "";

        private static string Join(IEnumerable<string> values)
        {
            var list = values.Where(v => !string.IsNullOrWhiteSpace(v)).Select(v => v.Trim()).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            return list.Count <= 2 ? string.Join(" / ", list) : string.Join(" / ", list.Take(2)) + " +" + (list.Count - 2);
        }
        public static List<GaGroup> Build(IEnumerable<GaItem> items, GaGroupBy by) =>
            items.GroupBy(i => i.Key(by), StringComparer.OrdinalIgnoreCase)
                 .OrderBy(g => g.Key, GroupOrder.Comparer(GroupMode.Profile))
                 .Select(g => new GaGroup
                 {
                     Key = g.Key, Instances = g.Count(),
                     Profiles = Join(g.Select(i => i.Profile)), Names = Join(g.Select(i => i.Name)), Visible = g.Count(i => i.State == GaState.Visible && !i.HiddenNow),
                     Behind = g.Count(i => i.State == GaState.Behind), Cut = g.Count(i => i.State == GaState.Cut), Outside = g.Count(i => i.State == GaState.Outside),
                     Hidden = g.Count(i => i.HiddenNow), Marked = g.Count(i => i.HasMark), Main = g.Count(i => i.IsMain),
                     Excluded = g.All(i => i.Excluded), Include = !g.All(i => i.Excluded)
                 }).ToList();
    }

    public sealed class GaVisibilityOptions
    {
        public bool HideBehind = true, HideCut, HideOutside = true, HideExcluded, CenterLinesOff, ReferenceLinesOff;
    }

    public enum GaPlacement { AlongAxis, Horizontal, Leader }
    /// <summary>Actions on marks selected in the drawing.</summary>
    public enum GaArrange { AlignRow, AlignColumn, Distribute, ToMember, Horizontal, Vertical, AlongPlus, AlongMinus, SidePlus, SideMinus }
    /// <summary>Which way the mark text runs.</summary>
    public enum GaAngleMode { AlongMember, Horizontal, Vertical, Fixed }
    public enum GaExisting { Skip, Replace }
    /// <summary>What a new mark shows. File = whatever the mark properties file says.</summary>
    public enum GaMarkContent { AssemblyAndProfile, AssemblyOverProfile, AssemblyOnly, File }

    public sealed class GaMarkOptions
    {
        public string AttributesFile = "standard";
        public GaPlacement Placement = GaPlacement.AlongAxis;
        public GaExisting Existing = GaExisting.Skip;
        public bool MainPartsOnly = true, DeleteMarksOfHiddenParts = true;
        /// <summary>Leader / side offset on paper in mm (converted with the view scale).</summary>
        public double LeaderOffset = 8;
        /// <summary>Where the mark sits relative to the part axis: 0 = on it, +1 = above/left, -1 = below/right.</summary>
        public int Side;
        /// <summary>Slide marks that overlap other marks to a free spot.</summary>
        public bool AvoidOverlaps = true;
        public GaMarkStyle Style = new GaMarkStyle();
        public GaMarkContent Content = GaMarkContent.AssemblyOverProfile;
        /// <summary>Do not mark plates (PL/FL/PLT/FLT profiles) or members shorter than MinPaperLength on paper.</summary>
        public bool SkipPlates = true;
        /// <summary>Where along the member the mark sits: 0 = start, 0.5 = middle, 1 = end.</summary>
        public double Along = 0.5;
        /// <summary>Neighbouring parallel members get their marks shifted alternately along the member (and to
        /// alternate sides when a side position is chosen), so a row of posts or braces does not line its marks up.</summary>
        public bool Stagger = true;
        public GaAngleMode Angle = GaAngleMode.AlongMember;
        /// <summary>Text angle in degrees for GaAngleMode.Fixed.</summary>
        public double FixedAngle;
        /// <summary>Rules per member type, first match wins (e.g. B* two lines with round frame, L* no mark).</summary>
        public List<GaMarkRule> Rules = new List<GaMarkRule>();

        public GaMarkOptions Clone()
        {
            var c = (GaMarkOptions)MemberwiseClone();
            c.Style = Style == null ? new GaMarkStyle() : (GaMarkStyle)Style.CloneStyle();
            c.Rules = new List<GaMarkRule>(Rules ?? new List<GaMarkRule>());
            return c;
        }

        /// <summary>First rule matching the member, or null.</summary>
        public GaMarkRule RuleFor(GaItem item) => (Rules ?? new List<GaMarkRule>()).FirstOrDefault(r => r.Matches(item));

        /// <summary>The options for one member after its rule (if any) is applied.</summary>
        public GaMarkOptions For(GaItem item)
        {
            var r = RuleFor(item); if (r == null) return this;
            var o = Clone();
            if (r.Content.HasValue) o.Content = r.Content.Value;
            if (r.TextHeight.HasValue) o.Style.TextHeight = r.TextHeight.Value;
            if (!string.IsNullOrWhiteSpace(r.FrameType)) o.Style.FrameType = r.FrameType;
            if (r.Along.HasValue) o.Along = r.Along.Value;
            if (r.Side.HasValue) o.Side = r.Side.Value;
            if (r.Angle.HasValue) o.Angle = r.Angle.Value;
            if (r.FixedAngle.HasValue) o.FixedAngle = r.FixedAngle.Value;
            if (r.Leader.HasValue) o.Placement = r.Leader.Value ? GaPlacement.Leader : GaPlacement.AlongAxis;
            return o;
        }

        /// <summary>Text angle for a member under these options.</summary>
        public double TextAngle(GaItem item)
        {
            switch (Angle)
            {
                case GaAngleMode.Horizontal: return 0;
                case GaAngleMode.Vertical: return 90;
                case GaAngleMode.Fixed: return FixedAngle;
                default: return GaGeometry.ReadableAngle(item);
            }
        }
        public double MinPaperLength = 10;
    }

    /// <summary>
    /// A mark rule for one member type. Empty / null values mean "use the general settings".
    /// Pattern uses * and ? (e.g. B*, IPE*, *RAFTER*), tested on assembly mark, profile and name (Field = Any) or one of them.
    /// </summary>
    public sealed class GaMarkRule
    {
        public ExclusionField Field = ExclusionField.Any;
        public string Pattern = "";
        public bool Skip;
        public GaMarkContent? Content;
        public double? TextHeight;
        public string FrameType = "";
        public double? Along;
        public int? Side;
        public GaAngleMode? Angle;
        public double? FixedAngle;
        public bool? Leader;

        public bool Matches(GaItem i) =>
            !string.IsNullOrWhiteSpace(Pattern) && new ExclusionRule { Field = Field, Pattern = Pattern }.Matches(i.Facts);

        public override string ToString()
        {
            if (Skip) return Pattern + "  →  no mark";
            var parts = new List<string>();
            if (Content.HasValue) parts.Add(Content == GaMarkContent.AssemblyOverProfile ? "2 lines" : Content == GaMarkContent.AssemblyAndProfile ? "mark + profile" : Content == GaMarkContent.AssemblyOnly ? "mark only" : "file text");
            if (TextHeight.HasValue) parts.Add(TextHeight.Value.ToString("0.##") + " mm");
            if (!string.IsNullOrWhiteSpace(FrameType)) parts.Add(FrameType);
            if (Angle.HasValue) parts.Add(Angle == GaAngleMode.Fixed ? (FixedAngle ?? 0).ToString("0.#") + "°" : Angle == GaAngleMode.AlongMember ? "along member" : Angle.Value.ToString().ToLowerInvariant());
            if (Along.HasValue) parts.Add("at " + Math.Round(Along.Value * 100) + "%");
            if (Side.HasValue) parts.Add(Side == 0 ? "on part" : Side > 0 ? "above/left" : "below/right");
            if (Leader.HasValue) parts.Add(Leader.Value ? "leader" : "no leader");
            return (Field == ExclusionField.Any ? "" : Field + ": ") + Pattern + "  →  " + (parts.Count == 0 ? "general settings" : string.Join(", ", parts));
        }
    }

    /// <summary>Look of a mark. Empty / zero values keep what the mark properties file says.</summary>
    public sealed class GaMarkStyle
    {
        public object CloneStyle() => MemberwiseClone();
        public bool Enabled = true;
        /// <summary>Text height on paper (mm). 0 = keep.</summary>
        public double TextHeight = 3.5;
        public string Font = "Arial";
        public bool Bold;
        /// <summary>Names from Tekla's own DrawingColors / FrameTypes lists (read at runtime).</summary>
        public string TextColor = "", FrameType = "", FrameColor = "";
    }

    public static class GaMarkFilter
    {
        private static readonly string[] PlatePrefixes = { "PLT", "PL", "FLT", "FL", "PLATE", "BPL" };
        public static bool IsPlate(string profile)
        {
            var p = (profile ?? "").Trim().ToUpperInvariant();
            return PlatePrefixes.Any(x => p.StartsWith(x) && p.Length > x.Length && (char.IsDigit(p[x.Length]) || p[x.Length] == '*'));
        }
        /// <summary>True when a member is worth a mark: not a plate, and long enough on paper (scale = 100 for 1:100).</summary>
        public static bool Worth(GaItem i, GaMarkOptions o, double scale)
        {
            if (!o.SkipPlates) return true;
            if (IsPlate(i.Profile)) return false;
            double len = i.HasAxis ? GaGeometry.AxisLength(i) : Math.Max(i.MaxX - i.MinX, i.MaxY - i.MinY);
            return len >= o.MinPaperLength * scale;
        }
    }

    /// <summary>Top-of-steel texts on members lying in the view plane.</summary>
    public sealed class GaLevelOptions
    {
        public string Prefix = "TOS ";
        public double TextHeight = 2.5;
        /// <summary>Distance from the member axis on paper (mm).</summary>
        public double Offset = 3;
        public bool MainPartsOnly = true;
        /// <summary>Only the first member per level per view (keeps busy plans readable).</summary>
        public bool OncePerLevel;
        /// <summary>Members whose projected axis is shorter than this on paper (mm) are skipped.</summary>
        public double MinLength = 15;
    }

    /// <summary>Assembly list placed on the sheet.</summary>
    public sealed class GaTableOptions
    {
        public double TextHeight = 2.5;
        public bool MainPartsOnly = true;
        public string Title = "ERECTION MARKS";
    }

    public sealed class GaTableRow { public string Mark, Profile; public int Quantity; public double Weight; }

    public static class GaTable
    {
        /// <summary>One row per assembly mark among the visible, non-excluded parts (counted once per model part).</summary>
        public static List<GaTableRow> Rows(IEnumerable<GaItem> items, bool mainOnly) =>
            items.Where(i => !i.Excluded && !i.HiddenNow && i.State == GaState.Visible && (!mainOnly || i.IsMain))
                 .GroupBy(i => i.ModelId).Select(g => g.First())
                 .GroupBy(i => string.IsNullOrWhiteSpace(i.Assembly) ? "(no mark)" : i.Assembly.Trim(), StringComparer.OrdinalIgnoreCase)
                 .OrderBy(g => g.Key, GroupOrder.Comparer(GroupMode.Assembly))
                 .Select(g => new GaTableRow
                 {
                     Mark = g.Key, Quantity = g.Count(), Weight = Math.Round(g.Sum(i => i.AssemblyWeight), 1),
                     Profile = string.Join(" / ", g.Select(i => i.Profile).Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).Take(2))
                 }).ToList();
    }

    // ───────────── Overlap avoidance (pure, testable) ─────────────
    public struct Box2
    {
        public double MinX, MinY, MaxX, MaxY;
        public Box2(double minX, double minY, double maxX, double maxY) { MinX = minX; MinY = minY; MaxX = maxX; MaxY = maxY; }
        public Box2 Shift(double dx, double dy) => new Box2(MinX + dx, MinY + dy, MaxX + dx, MaxY + dy);
        public bool Hits(Box2 o, double gap) => MinX < o.MaxX + gap && MaxX > o.MinX - gap && MinY < o.MaxY + gap && MaxY > o.MinY - gap;
        public double Width => MaxX - MinX; public double Height => MaxY - MinY;
    }

    public static class MarkLayout
    {
        /// <summary>
        /// For each new mark (in order) find the smallest move that clears all earlier boxes: first along its
        /// part axis (dir), then to either side of it. Returns the move per mark (0,0 = keep; NaN = no free spot).
        /// </summary>
        public static List<P2> Resolve(IList<Box2> fixedBoxes, IList<Box2> marks, IList<P2> axisDirections, double gap, int steps = 8, IList<double> maxAlong = null)
        {
            var placed = new List<Box2>(fixedBoxes); var moves = new List<P2>();
            for (int i = 0; i < marks.Count; i++)
            {
                var box = marks[i]; var dir = Normalize(axisDirections != null && i < axisDirections.Count ? axisDirections[i] : new P2(1, 0));
                var normal = new P2(-dir.Y, dir.X);
                double stepAlong = Math.Max(box.Width, box.Height) * 0.6 + gap, stepSide = Math.Max(box.Width, box.Height) * 0.7 + gap;
                double limit = maxAlong != null && i < maxAlong.Count && maxAlong[i] > 0 ? maxAlong[i] : double.MaxValue;
                P2? chosen = null;
                if (!placed.Any(p => box.Hits(p, gap))) chosen = new P2(0, 0);
                // 1) stay on the member: slide along its axis, nearest first, within the member length
                for (int k = 1; chosen == null && k <= steps * 2 && k * stepAlong <= limit; k++)
                    foreach (var c in new[] { Mul(dir, k * stepAlong), Mul(dir, -k * stepAlong) })
                        if (!placed.Any(p => box.Shift(c.X, c.Y).Hits(p, gap))) { chosen = c; break; }
                // 2) otherwise step off to a side (the engine adds a leader line)
                for (int k = 1; chosen == null && k <= steps; k++)
                    foreach (var c in new[] { Mul(normal, k * stepSide), Mul(normal, -k * stepSide) })
                        if (!placed.Any(p => box.Shift(c.X, c.Y).Hits(p, gap))) { chosen = c; break; }
                if (chosen == null) { moves.Add(new P2(double.NaN, double.NaN)); placed.Add(box); continue; }
                moves.Add(chosen.Value); placed.Add(box.Shift(chosen.Value.X, chosen.Value.Y));
            }
            return moves;
        }
        private static P2 Normalize(P2 v) { double l = Math.Sqrt(v.X * v.X + v.Y * v.Y); return l < 1e-9 ? new P2(1, 0) : new P2(v.X / l, v.Y / l); }
        private static P2 Mul(P2 v, double k) => new P2(v.X * k, v.Y * k);
    }

    // ───────────── Pre-issue check ─────────────
    public enum GaIssueKind { MissingMark, DuplicateMark, MarkOnHiddenPart, MarkOnExcludedPart, Unnumbered }

    public sealed class GaIssue
    {
        public GaIssueKind Kind; public string ViewLabel, Key; public List<int> DrawingIds = new List<int>();
        public string Text
        {
            get
            {
                switch (Kind)
                {
                    case GaIssueKind.MissingMark: return "Visible main part without mark";
                    case GaIssueKind.DuplicateMark: return "More than one mark on the same part";
                    case GaIssueKind.MarkOnHiddenPart: return "Mark on a part that is behind / cut / hidden";
                    case GaIssueKind.MarkOnExcludedPart: return "Mark on an excluded part";
                    default: return "Assembly not numbered (mark shows ?)";
                }
            }
        }
        public string Line => ViewLabel + "  ·  " + Key + "  ·  " + Text;
    }

    public static class GaCheck
    {
        /// <param name="marksPerSlot">number of marks found per "viewId:modelId".</param>
        public static List<GaIssue> Run(IList<GaItem> items, IDictionary<string, int> marksPerSlot)
        {
            var issues = new List<GaIssue>();
            foreach (var g in items.GroupBy(i => i.ViewId + ":" + i.ModelId))
            {
                var i = g.First(); marksPerSlot.TryGetValue(g.Key, out int marks);
                bool visible = !i.HiddenNow && i.State == GaState.Visible;
                GaIssueKind? kind = null;
                if (i.Excluded && marks > 0) kind = GaIssueKind.MarkOnExcludedPart;
                else if (!visible && marks > 0) kind = GaIssueKind.MarkOnHiddenPart;
                else if (visible && !i.Excluded && i.IsMain && marks == 0) kind = GaIssueKind.MissingMark;
                else if (marks > 1) kind = GaIssueKind.DuplicateMark;
                if (kind != null) issues.Add(new GaIssue { Kind = kind.Value, ViewLabel = i.ViewLabel, Key = Label(i), DrawingIds = g.Select(x => x.DrawingId).ToList() });
                if (visible && !i.Excluded && i.IsMain && (string.IsNullOrWhiteSpace(i.Assembly) || i.Assembly.Contains("?")))
                    issues.Add(new GaIssue { Kind = GaIssueKind.Unnumbered, ViewLabel = i.ViewLabel, Key = Label(i), DrawingIds = g.Select(x => x.DrawingId).ToList() });
            }
            return issues.OrderBy(x => x.Kind).ThenBy(x => x.ViewLabel).ThenBy(x => x.Key).ToList();
        }
        private static string Label(GaItem i) => (string.IsNullOrWhiteSpace(i.Assembly) ? "?" : i.Assembly) + " (" + i.Profile + ")";
    }

    /// <summary>A GA drawing in the model, for picking batch targets inside GA Tools.</summary>
    public sealed class GaDrawingInfo : Observable
    {
        private bool include;
        public string Key { get; set; }
        public string Mark { get; set; }
        public string Name { get; set; }
        public bool Locked { get; set; }
        public bool Include { get => include; set => Set(ref include, value); }
        public string Label => (Mark ?? "") + "   " + (Name ?? "") + (Locked ? "   (locked)" : "");
    }

    /// <summary>All GA Tools settings, saved per model as a named preset (Plan, Elevation...).</summary>
    public sealed class GaPreset
    {
        public string Name = "Default";
        public bool SelectedViewsOnly, AssembliesOnly = true; public double BehindCoveragePercent = 92;
        public GaVisibilityOptions Visibility = new GaVisibilityOptions();
        public GaMarkOptions Marks = new GaMarkOptions();
        public GaLevelOptions Levels = new GaLevelOptions();
        public bool RunCleanup = true, RunMarks = true, RunLevels, RunRestyle;
    }

    /// <summary>Everything GA Tools changed in one drawing, so it can be undone.</summary>
    public sealed class GaJournal
    {
        public string DrawingKey, DrawingMark;
        public List<int> HiddenIds = new List<int>();
        public List<int> CreatedMarkIds = new List<int>();
        public List<GaLineState> LineStates = new List<GaLineState>();
        /// <summary>Texts and table objects created by GA Tools (TOS levels, mark table).</summary>
        public List<int> CreatedTextIds = new List<int>();
        public int DeletedMarks;
    }
    public sealed class GaLineState { public int Id; public bool? Center, Reference; }
}
