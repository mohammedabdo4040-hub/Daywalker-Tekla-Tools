using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OpenDcs.Core;
using D = Tekla.Structures.Drawing;
using G = Tekla.Structures.Geometry3d;

namespace OpenDcs.Tekla
{
    public static class Legend
    {
        private const string OwnerProperty = "OpenDCS_Owner";
        // Keep the ownership marker stable to replace legends from 0.1.0 safely.
        private const string OwnerValue = "OpenDCS2026.Legend.v1";
        public static void Insert(D.Drawing drawing, Options options, IList<ColorGroup> rows,
            List<D.DrawingObject> inserted, IEnumerable<int> oldIds, CancellationToken token, G.Point pickedAnchor = null)
        {
            if (rows.Count == 0) return;
            rows = rows.OrderBy(r => r.Key, GroupOrder.Comparer(options.Mode)).ToList();
            var sheet = drawing.GetSheet();
            double height = options.LegendSize == LegendSize.Small ? 2.0 : options.LegendSize == LegendSize.Large ? 4.0 : 3.0;
            double box = height * 1.2, gap = Math.Max(2, height * 0.75);
            double ruler = Math.Min(85, sheet.Width - 2 * LegendLayout.Margin - box - gap);
            if (ruler <= 0) throw new InvalidOperationException("This sheet is too small for a legend.");
            // A moved title serves as the anchor. Ownership + recorded ID prevent touching other legends.
            var oldTitle = FindOwned(drawing, oldIds).OfType<D.Text>().Where(t => t.TextString == "Color Legend").OrderBy(t => t.InsertionPoint.X).ThenByDescending(t => t.InsertionPoint.Y).FirstOrDefault();
            var anchor = oldTitle == null ? null : Bounds(oldTitle);
            var titleColor = new ColorSpec { Hex = "#000000", Native = "Black" };
            var title = AddText(sheet, "Color Legend", height * 1.2, titleColor, inserted, true, ruler);
            var titleBounds = Bounds(title);
            var texts = new List<D.Text>(); var measures = new List<LegendMeasure>();
            foreach (var row in rows)
            {
                token.ThrowIfCancellationRequested();
                string label = row.Key + (options.LegendInfo == LegendInfo.LabelAndCount ? "  " + row.Count + " pcs" : "");
                var text = AddText(sheet, label, height, titleColor, inserted, false, ruler);
                var b = Bounds(text); texts.Add(text); measures.Add(new LegendMeasure(b.Width, b.Height));
            }
            var plan = LegendLayout.Build(sheet.Width, sheet.Height,
                new LegendMeasure(titleBounds.Width, titleBounds.Height), measures, box, gap, pickedAnchor?.X ?? anchor?.Left, pickedAnchor?.Y ?? anchor?.Top, pickedAnchor != null);
            for (int i = 0; i < plan.Columns.Count; i++)
            {
                var column = plan.Columns[i];
                var heading = i == 0 ? title : AddText(sheet, "Color Legend", height * 1.2, titleColor, inserted, true, ruler);
                AlignTopLeft(heading, column.X, column.Top);
            }
            foreach (var cell in plan.Cells)
            {
                token.ThrowIfCancellationRequested();
                var color = LegendStyle.DisplayColor(rows[cell.Row], options.FillMode);
                var a = new D.Rectangle.RectangleAttributes();
                ColorWriter.SetLine(a.Line, color);
                a.Hatch.Name = options.FillMode == FillMode.OpenHatch && rows[cell.Row].FaceEnabled && rows[cell.Row].Opacity < 100 ? "ANSI31" : "SOLID";
                a.Hatch.DrawBackgroundColor = a.Hatch.Name == "SOLID";
                if (!a.Hatch.DrawBackgroundColor) { a.Hatch.ScaleX = FillSettings.HatchScale(rows[cell.Row].Opacity); a.Hatch.ScaleY = a.Hatch.ScaleX; }
                if (!string.IsNullOrEmpty(color.Native) && Enum.TryParse(color.Native, out D.DrawingHatchColors native))
                { a.Hatch.Color = native; a.Hatch.BackgroundColor = native; }
                else
                { a.Hatch.TrueColor = SavedColor.RgbColor(color.Hex); a.Hatch.TrueBackgroundColor = SavedColor.RgbColor(color.Hex); }
                a.BehindModelObjects = false;
                double boxTop = cell.Top - (cell.Height - box) / 2;
                var rectangle = new D.Rectangle(sheet, new G.Point(cell.X, boxTop - box), new G.Point(cell.X + box, boxTop), a);
                InsertOwned(rectangle, inserted);
                AlignTopLeft(texts[cell.Row], cell.X + box + gap, cell.Top - (cell.Height - measures[cell.Row].Height) / 2);
            }
        }
        private sealed class TextBounds
        {
            public double Left, Top, Width, Height;
        }
        private static TextBounds Bounds(D.Text text)
        {
            var bounds = text.GetAxisAlignedBoundingBox();
            if (bounds == null || bounds.Width <= 0 || bounds.Height <= 0
                || double.IsNaN(bounds.Width) || double.IsNaN(bounds.Height))
                throw new InvalidOperationException("Tekla could not measure legend text: " + text.TextString);
            return new TextBounds { Left = bounds.UpperLeft.X, Top = bounds.UpperLeft.Y, Width = bounds.Width, Height = bounds.Height };
        }
        private static void AlignTopLeft(D.Text text, double x, double top)
        {
            // Tekla's insertion point is not necessarily the glyph's upper-left corner.
            var b = Bounds(text); var point = text.InsertionPoint;
            text.InsertionPoint = new G.Point(point.X + x - b.Left, point.Y + top - b.Top, point.Z);
            if (!text.Modify()) throw new InvalidOperationException("Could not position legend text.");
            var actual = Bounds(text);
            if (Math.Abs(actual.Left - x) > 0.2 || Math.Abs(actual.Top - top) > 0.2)
                throw new InvalidOperationException("Tekla rearranged a fixed legend text. Preview was cancelled to avoid overlapping labels.");
        }
        private static D.Text AddText(D.ViewBase view, string content, double height, ColorSpec color,
            List<D.DrawingObject> inserted, bool bold, double ruler)
        {
            // Explicitly override standard text settings: a saved standard can contain
            // leaders, free placing, rotation or a frame (visible in Screenshot 9).
            var font = new D.FontAttributes(SavedColor.RgbColor(color.Hex), height, "Arial", false, bold);
            if (!string.IsNullOrEmpty(color.Native) && Enum.TryParse(color.Native, out D.DrawingColors native)) font.Color = native;
            var attributes = new D.Text.TextAttributes()
            {
                Font = font, Alignment = D.TextAlignment.Left, Angle = 0,
                Frame = new D.Frame(D.FrameTypes.None, D.DrawingColors.Black),
                PreferredPlacing = D.PreferredTextPlacingTypes.PointPlacingType(),
                PlacingAttributes = new D.PlacingAttributes { IsFixed = true },
                UseWordWrapping = true, RulerWidth = ruler, TransparentBackground = true, CustomPresentation = ""
            };
            var text = new D.Text(view, new G.Point(10, 10), content, new D.PointPlacing(), attributes);
            InsertOwned(text, inserted); return text;
        }
        private static void InsertOwned(D.DrawingObject item, List<D.DrawingObject> inserted)
        {
            if (!item.Insert()) throw new InvalidOperationException("Tekla rejected a legend object.");
            inserted.Add(item);
            if (!item.SetUserProperty(OwnerProperty, OwnerValue)) throw new InvalidOperationException("Could not mark legend ownership.");
        }
        public static void DeleteOwned(D.Drawing drawing, IEnumerable<int> ids)
        {
            foreach (var item in FindOwned(drawing, ids)) if (!item.Delete()) throw new InvalidOperationException("Could not remove an old OpenDCS legend object.");
        }
        public static void HideOwned(D.Drawing drawing, IEnumerable<int> ids, List<D.DrawingObject> changed)
        {
            foreach (var item in FindOwned(drawing, ids))
            {
                if (!(item is D.IHideable h) || Convert.ToInt32(h.Hideable.IsHidden) != 0) continue;
                changed.Add(item); h.Hideable.HideFromDrawing();
                if (!item.Modify()) throw new InvalidOperationException("Could not hide the previous legend for preview.");
            }
        }
        public static void ShowAgain(IEnumerable<D.DrawingObject> changed)
        {
            foreach (var item in changed)
            {
                ((D.IHideable)item).Hideable.ShowInDrawing();
                if (!item.Modify()) throw new InvalidOperationException("Could not restore visibility of the previous legend.");
            }
        }
        public static List<D.DrawingObject> FindOwned(D.Drawing drawing, IEnumerable<int> ids)
        {
            var idSet = new HashSet<int>(ids); if (idSet.Count == 0) return new List<D.DrawingObject>();
            var objects = drawing.GetSheet().GetAllObjects(); var remove = new List<D.DrawingObject>();
            while (objects.MoveNext())
            {
                var item = objects.Current;
                if (!idSet.Contains(Identity.ObjectId(item))) continue;
                string owner = "";
                if (item.GetUserProperty(OwnerProperty, ref owner) && owner == OwnerValue) remove.Add(item);
            }
            return remove;
        }
    }
}
