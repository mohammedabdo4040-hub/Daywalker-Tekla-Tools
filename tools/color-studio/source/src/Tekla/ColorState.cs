using System;
using System.Drawing;
using OpenDcs.Core;
using D = Tekla.Structures.Drawing;

namespace OpenDcs.Tekla
{
    public sealed class SavedColor
    {
        public int Native;
        public string Rgb;
        public static SavedColor Capture(D.LineTypeAttributes line)
        {
            var s = new SavedColor { Native = (int)line.Color };
            if (!Enum.IsDefined(typeof(D.DrawingColors), line.Color)) s.Rgb = Hex(line.TrueColor.RGBColor);
            return s;
        }
        public static SavedColor Capture(D.HatchAttributes hatch, bool background)
        {
            var native = background ? hatch.BackgroundColor : hatch.Color;
            var s = new SavedColor { Native = (int)native };
            if (!Enum.IsDefined(typeof(D.DrawingHatchColors), native)) s.Rgb = Hex((background ? hatch.TrueBackgroundColor : hatch.TrueColor).RGBColor);
            return s;
        }
        public void Restore(D.LineTypeAttributes line)
        { if (Rgb == null) line.Color = (D.DrawingColors)Native; else line.TrueColor = RgbColor(Rgb); }
        public void Restore(D.HatchAttributes hatch, bool background)
        {
            if (background) { if (Rgb == null) hatch.BackgroundColor = (D.DrawingHatchColors)Native; else hatch.TrueBackgroundColor = RgbColor(Rgb); }
            else { if (Rgb == null) hatch.Color = (D.DrawingHatchColors)Native; else hatch.TrueColor = RgbColor(Rgb); }
        }
        public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        public static D.TeklaDrawingColor RgbColor(string hex) => new D.TeklaDrawingColor(ColorTranslator.FromHtml(hex));
    }

    public sealed class HatchState
    {
        public string Name;
        public bool Background;
        public double? ScaleX, ScaleY, Angle;
        public bool? AutomaticScaling;
        public SavedColor Color, BackgroundColor;
        public static HatchState Capture(D.HatchAttributes h) => new HatchState
        { Name = h.Name, Background = h.DrawBackgroundColor, Color = SavedColor.Capture(h, false), BackgroundColor = SavedColor.Capture(h, true), ScaleX = h.ScaleX, ScaleY = h.ScaleY, Angle = h.Angle, AutomaticScaling = (h as D.ModelObjectHatchAttributes)?.AutomaticScaling };
        public void Restore(D.HatchAttributes h)
        { h.Name = Name; h.DrawBackgroundColor = Background; Color.Restore(h, false); BackgroundColor.Restore(h, true);
            if (ScaleX.HasValue) h.ScaleX = ScaleX.Value; if (ScaleY.HasValue) h.ScaleY = ScaleY.Value; if (Angle.HasValue) h.Angle = Angle.Value;
            if (AutomaticScaling.HasValue && h is D.ModelObjectHatchAttributes m) m.AutomaticScaling = AutomaticScaling.Value; }
    }

    public sealed class PartColorState
    {
        public int ObjectId;
        public string ModelId;
        public SavedColor Visible, Hidden, OwnHidden, Section;
        public HatchState Face, SectionFace;
        public static PartColorState Capture(D.Part p, string modelId)
        {
            return Capture(p.Attributes, Identity.ObjectId(p), modelId);
        }
        public static PartColorState Capture(D.Part.PartAttributes a, int objectId, string modelId)
        {
            return new PartColorState { ObjectId = objectId, ModelId = modelId,
                Visible = SavedColor.Capture(a.VisibleLines), Hidden = SavedColor.Capture(a.HiddenLines),
                OwnHidden = SavedColor.Capture(a.OwnHiddenLines), Section = SavedColor.Capture(a.SectionLines),
                Face = HatchState.Capture(a.FaceHatch), SectionFace = HatchState.Capture(a.SectionFaceHatch) };
        }
        public void Restore(D.Part part)
        {
            // Preserve geometry, representation, line types, marks, dimensions and
            // all non-color settings. Only the fields this tool changes are restored.
            var a = part.Attributes;
            RestoreAttributes(a);
            part.Attributes = a;
            if (!part.Modify()) throw new InvalidOperationException("Restore failed for drawing object " + ObjectId);
        }
        public void RestoreAttributes(D.Part.PartAttributes a)
        {
            Visible.Restore(a.VisibleLines); Hidden.Restore(a.HiddenLines); OwnHidden.Restore(a.OwnHiddenLines); Section.Restore(a.SectionLines);
            Face.Restore(a.FaceHatch); SectionFace.Restore(a.SectionFaceHatch);
        }
    }

    public static class ColorWriter
    {
        public static void Validate(ColorGroup group)
        {
            group.Line.Validate(); group.Face.Validate();
            if (!string.IsNullOrEmpty(group.Line.Native)
                && (!Enum.TryParse(group.Line.Native, out D.DrawingColors line) || !Enum.IsDefined(typeof(D.DrawingColors), line) || line == D.DrawingColors.Invisible))
                throw new InvalidOperationException("Unsupported visible line color: " + group.Line.Native);
            if (!string.IsNullOrEmpty(group.Face.Native)
                && (!Enum.TryParse(group.Face.Native, out D.DrawingHatchColors face) || !Enum.IsDefined(typeof(D.DrawingHatchColors), face)))
                throw new InvalidOperationException("Unsupported face color: " + group.Face.Native);
        }
        public static void SetLine(D.LineTypeAttributes line, ColorSpec color)
        {
            if (!string.IsNullOrEmpty(color.Native))
            {
                if (!Enum.TryParse(color.Native, out D.DrawingColors native) || !Enum.IsDefined(typeof(D.DrawingColors), native))
                    throw new InvalidOperationException("Unsupported Tekla color: " + color.Native);
                line.Color = native;
            }
            else line.TrueColor = SavedColor.RgbColor(color.Hex);
        }
        private static void SetHatch(D.HatchAttributes hatch, ColorGroup group, Options options)
        {
            if (!group.FaceEnabled || group.Opacity <= 0) { hatch.Name = ""; hatch.DrawBackgroundColor = false; return; }
            if (options.FillMode == FillMode.OpenHatch && group.Opacity < 100)
            {
                hatch.Name = "ANSI31"; hatch.DrawBackgroundColor = false;
                hatch.ScaleX = FillSettings.HatchScale(group.Opacity); hatch.ScaleY = hatch.ScaleX; hatch.Angle = 0;
                if (hatch is D.ModelObjectHatchAttributes m) m.AutomaticScaling = false;
                if (!string.IsNullOrEmpty(group.Face.Native)) hatch.Color = (D.DrawingHatchColors)Enum.Parse(typeof(D.DrawingHatchColors), group.Face.Native);
                else hatch.TrueColor = SavedColor.RgbColor(group.Face.Hex);
                return;
            }
            hatch.Name = "SOLID";
            hatch.DrawBackgroundColor = true;
            if (group.Opacity == 100 && !string.IsNullOrEmpty(group.Face.Native))
            {
                if (!Enum.TryParse(group.Face.Native, out D.DrawingHatchColors c) || !Enum.IsDefined(typeof(D.DrawingHatchColors), c))
                    throw new InvalidOperationException("Unsupported hatch color: " + group.Face.Native);
                hatch.Color = c; hatch.BackgroundColor = c;
            }
            else
            {
                var color = SavedColor.RgbColor(Palette.FaceTint(group.Face.Hex, group.Opacity));
                hatch.TrueColor = color; hatch.TrueBackgroundColor = color;
            }
        }
        private static D.Part.PartAttributes Desired(D.Part p, ColorGroup group, Options options, PartColorState baseline)
        {
            var a = p.Attributes;
            // Line Off restores original line colors; it does not make geometry disappear.
            if (options.Visible) { if (group.LineEnabled) SetLine(a.VisibleLines, group.Line); else baseline.Visible.Restore(a.VisibleLines); }
            if (options.Hidden)
            {
                if (group.LineEnabled) { SetLine(a.HiddenLines, group.Line); SetLine(a.OwnHiddenLines, group.Line); }
                else { baseline.Hidden.Restore(a.HiddenLines); baseline.OwnHidden.Restore(a.OwnHiddenLines); }
            }
            if (options.Section) { if (group.LineEnabled) SetLine(a.SectionLines, group.Line); else baseline.Section.Restore(a.SectionLines); }
            SetHatch(a.FaceHatch, group, options);
            if (options.SectionFace) SetHatch(a.SectionFaceHatch, group, options);
            return a;
        }
        public static bool Same(PartColorState a, PartColorState b) => Newtonsoft.Json.JsonConvert.SerializeObject(a) == Newtonsoft.Json.JsonConvert.SerializeObject(b);
        public static bool NeedsChange(D.Part p, ColorGroup group, Options options, PartColorState baseline)
        {
            var originalAttributes = p.Attributes;
            var before = PartColorState.Capture(originalAttributes, Identity.ObjectId(p), baseline.ModelId);
            try
            {
                var after = PartColorState.Capture(Desired(p, group, options, baseline), baseline.ObjectId, baseline.ModelId);
                return !Same(before, after);
            }
            finally
            {
                // API attribute getters may return cached mutable objects. A comparison
                // must leave both the wrapper and drawing unchanged: no Modify is called.
                before.RestoreAttributes(originalAttributes); p.Attributes = originalAttributes;
            }
        }
        public static void Apply(D.Part p, ColorGroup group, Options options, PartColorState baseline)
        {
            p.Attributes = Desired(p, group, options, baseline);
            if (!p.Modify()) throw new InvalidOperationException("Tekla rejected color changes for object " + Identity.ObjectId(p));
        }
    }
}
