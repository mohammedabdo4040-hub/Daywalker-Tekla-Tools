using System;
using System.Collections.Generic;
using System.Linq;

namespace OpenDcs.Core
{
    public sealed class LegendMeasure
    {
        public double Width, Height;
        public LegendMeasure(double width, double height) { Width = width; Height = height; }
    }
    public sealed class LegendCell
    {
        public int Row, Column;
        public double X, Top, Height;
    }
    public sealed class LegendColumn
    {
        public double X, Top, Width, Height;
    }
    public sealed class LegendPlan
    {
        public List<LegendColumn> Columns = new List<LegendColumn>();
        public List<LegendCell> Cells = new List<LegendCell>();
    }
    public static class LegendLayout
    {
        public const double Margin = 10;
        public static LegendPlan Build(double sheetWidth, double sheetHeight, LegendMeasure title,
            IList<LegendMeasure> labels, double swatch, double gap, double? preferredX = null, double? preferredTop = null, bool requireAnchor = false)
        {
            if (!Positive(sheetWidth) || !Positive(sheetHeight) || !Positive(swatch) || !Positive(gap)
                || title == null || !Positive(title.Width) || !Positive(title.Height)
                || labels == null || labels.Any(x => x == null || !Positive(x.Width) || !Positive(x.Height)))
                throw new InvalidOperationException("Tekla returned invalid legend measurements.");
            if (preferredX.HasValue && preferredTop.HasValue)
            {
                var kept = TryBuild(sheetWidth, sheetHeight, title, labels, swatch, gap, preferredX.Value, preferredTop.Value);
                if (kept != null) return kept;
                if (requireAnchor) throw new InvalidOperationException("Legend does not fit at the picked point. Pick a point farther left or higher, or select a smaller legend size.");
            }
            var plan = TryBuild(sheetWidth, sheetHeight, title, labels, swatch, gap, Margin, sheetHeight - Margin);
            if (plan == null) throw new InvalidOperationException("Legend does not fit inside this sheet at the selected size. Choose Small, skip some legend rows, or use a larger sheet.");
            return plan;
        }
        private static bool Positive(double x) => !double.IsNaN(x) && !double.IsInfinity(x) && x > 0;
        private static LegendPlan TryBuild(double w, double h, LegendMeasure title, IList<LegendMeasure> rows,
            double swatch, double gap, double x, double top)
        {
            if (!Positive(x) || !Positive(top) || x < Margin || top > h - Margin || top <= Margin) return null;
            var result = new LegendPlan(); int index = 0;
            while (index < rows.Count)
            {
                double offset = title.Height + gap * 1.5;
                var column = new LegendColumn { X = x, Top = top, Width = title.Width };
                int start = index, columnIndex = result.Columns.Count;
                while (index < rows.Count)
                {
                    double height = Math.Max(swatch, rows[index].Height);
                    if (top - offset - height < Margin) break;
                    result.Cells.Add(new LegendCell { Row = index, Column = columnIndex, X = x, Top = top - offset, Height = height });
                    column.Width = Math.Max(column.Width, swatch + gap + rows[index].Width);
                    column.Height = offset + height;
                    offset += height + gap; index++;
                }
                if (start == index || x + column.Width > w - Margin) return null;
                result.Columns.Add(column); x += column.Width + gap * 3;
            }
            return result;
        }
    }
    public static class LegendStyle
    {
        public static bool HasColor(ColorGroup row, Options options) =>
            !row.Skip && !row.SkipLegend && ((row.FaceEnabled && row.Opacity > 0)
                || (row.LineEnabled && (options.Visible || options.Hidden || options.Section)));
        public static ColorSpec DisplayColor(ColorGroup row, FillMode mode = FillMode.WhiteTint)
        {
            // Face-first: black outlines must not turn every filled-part legend key black.
            if (row.FaceEnabled && row.Opacity > 0)
                return (row.Opacity >= 100 || mode == FillMode.OpenHatch) ? row.Face.Copy() : new ColorSpec { Hex = Palette.FaceTint(row.Face.Hex, row.Opacity) };
            return row.Line.Copy();
        }
    }
}
