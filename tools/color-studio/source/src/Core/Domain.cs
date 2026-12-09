using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;

namespace OpenDcs.Core
{
    public enum GroupMode { Profile, Phase, Material, Class, Assembly, UDA }
    public enum ScanSource { WholeModel, OpenDrawing, SelectedDrawings }
    public enum DrawingKind { All, GA, Assembly, CastUnit, SinglePart }
    public enum ApplyScope { OpenDrawing, SelectedDrawings, AllDrawings }
    public enum ViewScope { AllViews, ThreeDOnly }
    public enum LegendInfo { Label, LabelAndCount }
    public enum LegendSize { Small, Medium, Large }
    public enum FillMode { WhiteTint, OpenHatch }

    public abstract class Observable : INotifyPropertyChanged
    {
        public event PropertyChangedEventHandler PropertyChanged;
        protected bool Set<T>(ref T field, T value, [CallerMemberName] string name = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value)) return false;
            field = value; Changed(name); return true;
        }
        public void Changed(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public sealed class ColorSpec
    {
        public string Hex { get; set; } = "#E73C32";
        public string Native { get; set; }
        public string Label => string.IsNullOrEmpty(Native) ? Hex.ToUpperInvariant() : Native;
        public ColorSpec Copy() => new ColorSpec { Hex = Hex, Native = Native };
        public void Validate()
        {
            if (Hex == null || Hex.Length != 7 || Hex[0] != '#' || !int.TryParse(Hex.Substring(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out _))
                throw new ArgumentException("A color must use #RRGGBB.");
        }
    }

    public sealed class ColorGroup : Observable
    {
        public string Key { get; set; }
        public int Number { get; set; }
        public int Count { get; set; }
        public double Weight { get; set; }
        public bool AllPlates { get; set; }
        public string ModelClass { get; set; }
        private bool lineEnabled = true, faceEnabled, skip, skipLegend;
        private double opacity = 50;
        private ColorSpec line = new ColorSpec(), face = new ColorSpec();
        public bool LineEnabled { get => lineEnabled; set { if (Set(ref lineEnabled, value)) Changed(nameof(LineLabel)); } }
        public bool FaceEnabled { get => faceEnabled; set { if (Set(ref faceEnabled, value)) Changed(nameof(FaceLabel)); } }
        public bool Skip { get => skip; set => Set(ref skip, value); }
        public bool SkipLegend { get => skipLegend; set => Set(ref skipLegend, value); }
        public double Opacity { get => opacity; set { if (double.IsNaN(value) || double.IsInfinity(value)) return; Set(ref opacity, Math.Max(0, Math.Min(100, value))); } }
        public ColorSpec Line { get => line; set { if (Set(ref line, value)) Changed(nameof(LineLabel)); } }
        public ColorSpec Face { get => face; set { if (Set(ref face, value)) Changed(nameof(FaceLabel)); } }
        public string LineLabel => LineEnabled ? Line.Label : "OFF";
        public string FaceLabel => FaceEnabled ? Face.Label : "OFF";
        public void CopyStyle(ColorGroup source)
        {
            Line = source.Line.Copy(); Face = source.Face.Copy(); LineEnabled = source.LineEnabled;
            FaceEnabled = source.FaceEnabled; Opacity = source.Opacity; Skip = source.Skip; SkipLegend = source.SkipLegend;
        }
        public ColorGroup Copy()
        {
            var result = new ColorGroup { Key = Key, Number = Number, Count = Count, Weight = Weight, AllPlates = AllPlates, ModelClass = ModelClass };
            result.CopyStyle(this); return result;
        }
    }

    public sealed class Options : Observable
    {
        private GroupMode mode;
        private string uda = "";
        public GroupMode Mode { get => mode; set => Set(ref mode, value); }
        public string Uda { get => uda; set => Set(ref uda, value?.Trim() ?? ""); }
        public ScanSource ScanFrom { get; set; }
        public DrawingKind DrawingType { get; set; } = DrawingKind.All;
        public ApplyScope Scope { get; set; }
        public ViewScope Views { get; set; }
        public bool Visible { get; set; } = true;
        public bool Hidden { get; set; } = true;
        public bool Section { get; set; } = true;
        public bool SectionFace { get; set; } = true;
        public FillMode FillMode { get; set; }
        public bool ChangesOnly { get; set; } = true;
        public bool AddLegend { get; set; }
        public bool SkipPlatesInLegend { get; set; }
        public LegendInfo LegendInfo { get; set; }
        public LegendSize LegendSize { get; set; } = LegendSize.Medium;
        public Options Copy() => (Options)MemberwiseClone();
        public void Validate()
        {
            if (!Enum.IsDefined(typeof(GroupMode), Mode) || !Enum.IsDefined(typeof(ScanSource), ScanFrom) || !Enum.IsDefined(typeof(DrawingKind), DrawingType)
                || !Enum.IsDefined(typeof(ApplyScope), Scope) || !Enum.IsDefined(typeof(ViewScope), Views) || !Enum.IsDefined(typeof(LegendInfo), LegendInfo) || !Enum.IsDefined(typeof(LegendSize), LegendSize) || !Enum.IsDefined(typeof(FillMode), FillMode))
                throw new InvalidOperationException("Invalid scope or grouping option.");
            if (Mode == GroupMode.UDA && string.IsNullOrWhiteSpace(Uda)) throw new InvalidOperationException("Enter the UDA name before scanning.");
        }
        public string ScanIdentity => Mode + ":" + (Mode == GroupMode.UDA ? Uda : "");
    }

    public sealed class PartData
    {
        public string Id, Profile, Phase, Material, Class, Assembly, Uda, Name;
        public double Weight;
        public bool IsPlate;
        public string Key(GroupMode mode)
        {
            string value;
            switch (mode)
            {
                case GroupMode.Phase: value = Phase; break;
                case GroupMode.Material: value = Material; break;
                case GroupMode.Class: value = Class; break;
                case GroupMode.Assembly: value = Assembly; break;
                case GroupMode.UDA: value = Uda; break;
                default: value = Profile; break;
            }
            return string.IsNullOrWhiteSpace(value) ? "(not set)" : value.Trim();
        }
    }

    public static class Grouping
    {
        public static List<ColorGroup> Build(IEnumerable<PartData> parts, GroupMode mode)
        {
            var rows = parts.GroupBy(p => p.Id).Select(g => g.First())
                .GroupBy(p => p.Key(mode), StringComparer.OrdinalIgnoreCase)
                .OrderBy(g => g.Key, GroupOrder.Comparer(mode))
                .Select((g, i) => new ColorGroup
                {
                    Key = g.Key, Number = i + 1, Count = g.Count(), Weight = g.Sum(p => p.Weight),
                    AllPlates = g.All(p => p.IsPlate), ModelClass = g.Select(p => p.Class).Distinct().Count() == 1 ? g.First().Class : null,
                    Line = Palette.Default(g.Key, mode, i), Face = Palette.Default(g.Key, mode, i), Opacity = 50
                }).ToList();
            Palette.SeparateDefaults(rows, mode);
            return rows;
        }
    }

    public static class Palette
    {
        // 0.6: strong print-safe colors (each at least 4.5:1 contrast on white paper).
        // The previous set included light cyan/yellow/orange (~2:1) which looked faded as thin lines.
        private static readonly string[] Base = { "#D32F2F", "#1565C0", "#2E7D32", "#C25400", "#6A1B9A", "#00796B", "#AD1457", "#5D4037", "#283593", "#6B6B00", "#0277BD", "#7B1FA2" };
        public static ColorSpec Default(string key, GroupMode mode, int index)
        {
            string p = (key ?? "").ToUpperInvariant();
            if (mode == GroupMode.Profile)
            {
                string[] families = { "IPE", "HEA", "HEB", "HEM", "RHS", "SHS", "CHS", "PL", "L", "UPN", "UPE" };
                int f = Array.FindIndex(families, s => p.StartsWith(s, StringComparison.Ordinal));
                if (f >= 0) return new ColorSpec { Hex = OkLch.Strong(StableHash(p) % 360, (StableHash(p) / 360) % 2 == 0 ? 0.50 : 0.57) };
            }
            return new ColorSpec { Hex = index < Base.Length ? Base[index] : OkLch.Strong((index * 137.507764) % 360, index % 2 == 0 ? 0.50 : 0.57) };
        }
        public static void SeparateDefaults(IList<ColorGroup> rows, GroupMode mode)
        {
            // Resolve near-duplicate default swatches across the current scan.
            // User colors and loaded presets are restored by the controller after this step.
            var used = new List<double[]>();
            var usedHex = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var candidates = Enumerable.Range(0, 96).Select(i => OkLch.Strong((i * 137.507764) % 360,
                i % 3 == 0 ? 0.48 : i % 3 == 1 ? 0.55 : 0.62)).ToArray();
            var candidateLab = candidates.Select(Lab).ToArray();
            var nearest = Enumerable.Repeat(double.MaxValue, candidates.Length).ToArray();
            foreach (var row in rows.OrderBy(r => r.Key, StringComparer.OrdinalIgnoreCase))
            {
                var candidate = Default(row.Key, mode, Math.Max(0, row.Number - 1));
                var lab = Lab(candidate.Hex);
                if (used.Count > 0 && used.Min(c => LabDistance(c, lab)) < 22)
                {
                    int best = 0;
                    for (int i = 1; i < nearest.Length; i++) if (nearest[i] > nearest[best]) best = i;
                    candidate.Hex = candidates[best]; lab = candidateLab[best];
                }
                int attempt = 0;
                while (usedHex.Contains(candidate.Hex))
                {
                    candidate.Hex = OkLch.Strong((StableHash((row.Key ?? "").ToUpperInvariant()) + ++attempt * 137.507764) % 360,
                        .46 + (attempt % 4) * .05);
                    if (attempt > 4096) throw new InvalidOperationException("Too many groups for automatic distinct colors. Split the scan or use a preset.");
                }
                lab = Lab(candidate.Hex); usedHex.Add(candidate.Hex);
                row.Line = candidate; row.Face = candidate.Copy(); used.Add(lab);
                for (int i = 0; i < nearest.Length; i++) nearest[i] = Math.Min(nearest[i], LabDistance(candidateLab[i], lab));
            }
        }

        public static double WhiteContrast(string hex)
        {
            var c = Channels(hex);
            return 1.05 / (.2126 * c[0] + .7152 * c[1] + .0722 * c[2] + .05);
        }
        public static string ContrastText(string hex)
        {
            var channels = Channels(hex);
            double luminance = .2126 * channels[0] + .7152 * channels[1] + .0722 * channels[2];
            return (luminance + .05) / .05 >= 1.05 / (luminance + .05) ? "#000000" : "#FFFFFF";
        }
        private static double[] Channels(string hex)
        {
            new ColorSpec { Hex = hex }.Validate();
            return Enumerable.Range(0, 3).Select(i =>
            {
                double c = int.Parse(hex.Substring(1 + 2 * i, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
                return c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
            }).ToArray();
        }
        internal static double[] Lab(string hex)
        {
            var c = Channels(hex);
            double x = (.4124564 * c[0] + .3575761 * c[1] + .1804375 * c[2]) / .95047;
            double y = .2126729 * c[0] + .7151522 * c[1] + .0721750 * c[2];
            double z = (.0193339 * c[0] + .1191920 * c[1] + .9503041 * c[2]) / 1.08883;
            Func<double,double> f = v => v > .008856 ? Math.Pow(v, 1.0 / 3) : 7.787 * v + 16.0 / 116;
            return new[] { 116 * f(y) - 16, 500 * (f(x) - f(y)), 200 * (f(y) - f(z)) };
        }
        public static double Distance(string first, string second)
        {
            return LabDistance(Lab(first), Lab(second));
        }
        internal static double LabDistance(double[] a, double[] b)
        {
            double l = a[0] - b[0], u = a[1] - b[1], v = a[2] - b[2];
            return Math.Sqrt(l * l + u * u + v * v);
        }
        private static uint StableHash(string text) { uint h = 2166136261; foreach (char c in text) { h ^= c; h *= 16777619; } return h; }
        internal static string Distinct(double hue, double saturation, double value)
        {
            double c = value * saturation, x = c * (1 - Math.Abs(hue / 60 % 2 - 1)), m = value - c;
            double r = 0, g = 0, b = 0;
            if (hue < 60) { r = c; g = x; } else if (hue < 120) { r = x; g = c; }
            else if (hue < 180) { g = c; b = x; } else if (hue < 240) { g = x; b = c; }
            else if (hue < 300) { r = x; b = c; } else { r = c; b = x; }
            return $"#{(int)Math.Round((r + m) * 255):X2}{(int)Math.Round((g + m) * 255):X2}{(int)Math.Round((b + m) * 255):X2}";
        }
        // Drawing API exposes RGB hatches, not alpha. This is a paper-white tint,
        // not geometric transparency. This is a documented limitation.
        public static string FaceTint(string hex, double opacity)
        {
            new ColorSpec { Hex = hex }.Validate();
            if (double.IsNaN(opacity) || double.IsInfinity(opacity) || opacity < 0 || opacity > 100) throw new ArgumentOutOfRangeException(nameof(opacity));
            // 0.6: perceptual tint. Lighten in OKLab while keeping most of the chroma, instead of
            // mixing with white in RGB (which roughly halved saturation and looked washed out).
            return OkLch.Tint(hex, opacity / 100.0);
        }
    }

    public sealed class RunResult
    {
        public int Drawings, Colored, Skipped, Failed, Restored;
        public readonly List<string> Messages = new List<string>();
        public override string ToString() => $"{Drawings} drawing(s), {Colored} colored, {Skipped} skipped, {Restored} restored, {Failed} failed.";
    }

    /// <summary>OKLab / OKLCH helpers (Björn Ottosson's OKLab). Used to build vivid, print-safe colors.</summary>
    public static class OkLch
    {
        private static double Lin(double c) => c <= .04045 ? c / 12.92 : Math.Pow((c + .055) / 1.055, 2.4);
        private static double Gam(double c) => c <= .0031308 ? 12.92 * c : 1.055 * Math.Pow(c, 1 / 2.4) - .055;
        public static double[] ToOkLab(string hex)
        {
            new ColorSpec { Hex = hex }.Validate();
            double r = Lin(int.Parse(hex.Substring(1, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0);
            double g = Lin(int.Parse(hex.Substring(3, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0);
            double b = Lin(int.Parse(hex.Substring(5, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0);
            double l = Math.Pow(.4122214708 * r + .5363325363 * g + .0514459929 * b, 1 / 3.0);
            double m = Math.Pow(.2119034982 * r + .6806995451 * g + .1073969566 * b, 1 / 3.0);
            double s = Math.Pow(.0883024619 * r + .2817188376 * g + .6299787005 * b, 1 / 3.0);
            return new[] { .2104542553 * l + .7936177850 * m - .0040720468 * s, 1.9779984951 * l - 2.4285922050 * m + .4505937099 * s, .0259040371 * l + .7827717662 * m - .8086757660 * s };
        }
        private static double[] ToLinearRgb(double L, double a, double b)
        {
            double l = Math.Pow(L + .3963377774 * a + .2158037573 * b, 3), m = Math.Pow(L - .1055613458 * a - .0638541728 * b, 3), s = Math.Pow(L - .0894841775 * a - 1.2914855480 * b, 3);
            return new[] { 4.0767416621 * l - 3.3077115913 * m + .2309699292 * s, -1.2684380046 * l + 2.6097574011 * m - .3413193965 * s, -.0041960863 * l - .7034186147 * m + 1.7076147010 * s };
        }
        /// <summary>Color with lightness L and hue (radians), using the largest chroma up to maxChroma that fits sRGB.</summary>
        public static string FromLch(double L, double maxChroma, double hue)
        {
            double lo = 0, hi = Math.Max(0, maxChroma);
            for (int i = 0; i < 32; i++)
            {
                double mid = (lo + hi) / 2; var c = ToLinearRgb(L, mid * Math.Cos(hue), mid * Math.Sin(hue));
                if (c.All(v => v >= -1e-4 && v <= 1 + 1e-4)) lo = mid; else hi = mid;
            }
            var rgb = ToLinearRgb(L, lo * Math.Cos(hue), lo * Math.Sin(hue));
            return "#" + string.Concat(rgb.Select(v => ((int)Math.Round(Math.Max(0, Math.Min(1, Gam(Math.Max(0, Math.Min(1, v))))) * 255)).ToString("X2", CultureInfo.InvariantCulture)));
        }
        /// <summary>Most saturated color of a hue (degrees) at lightness L. L 0.48-0.60 gives about 4-6:1 contrast on white.</summary>
        public static string Strong(double hueDegrees, double lightness) => FromLch(lightness, .26, hueDegrees * Math.PI / 180);
        /// <summary>Face fill: a = 1 keeps the color; smaller a lightens toward paper while keeping chroma.</summary>
        public static string Tint(string hex, double a)
        {
            a = Math.Max(0, Math.Min(1, a));
            if (a >= 1) return hex.ToUpperInvariant();
            if (a <= 0) return "#FFFFFF";
            var lab = ToOkLab(hex); double C = Math.Sqrt(lab[1] * lab[1] + lab[2] * lab[2]), h = Math.Atan2(lab[2], lab[1]);
            return FromLch(lab[0] + (.965 - lab[0]) * (1 - a), C * (.45 + .55 * a), h);
        }
    }
}
